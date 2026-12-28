/// Shares the live database with CatalogIntrospectionTests — see the note there.
[<Xunit.Collection("live-database")>]
module Strata.Tests.CliTests

open System
open System.Diagnostics
open System.IO
open Xunit
open Npgsql

/// Running `strata` as a process, and asserting on what it returns.
///
/// ## Why this exists
///
/// Several commands' contracts ARE their exit codes. `drift` answers 0 for a
/// match, 1 for a difference and 2 for could-not-tell; `compile` refuses a
/// project it could not read whole with 1; `deploy` refuses a version mismatch
/// with 2. Every one of those was verified by hand and written into a work-item
/// conclusion — evidence that does not re-run, and therefore evidence that stops
/// being true without anyone noticing.
///
/// The unit tests cover the functions underneath. What they cannot cover is the
/// wiring: a command dispatched on the wrong branch, a flag that no longer
/// reaches the function that reads it, an exit code lost on the way out of
/// `main`. That wiring has already been wrong once in this session — `add` took
/// `--project`'s VALUE as a path to add, because positional arguments were
/// "everything not starting with --".
module private Cli =

    let connectionString =
        match Environment.GetEnvironmentVariable "STRATA_TEST_PG" with
        | null | "" -> None
        | value -> Some value

    /// The binary this test assembly was built alongside.
    ///
    /// Located from the test assembly's own directory rather than by rebuilding:
    /// a test that invokes `dotnet build` is a test that can pass because it
    /// rebuilt something the rest of the suite did not use.
    let binary =
        let candidate =
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Strata.Cli", "bin")

        if not (Directory.Exists candidate) then
            None
        else
            Directory.GetFiles(candidate, "strata.dll", SearchOption.AllDirectories)
            |> Array.sortByDescending (fun p -> File.GetLastWriteTimeUtc p)
            |> Array.tryHead

    type Outcome =
        { ExitCode: int
          Stdout: string
          Stderr: string }

        member this.Output = this.Stdout + "\n" + this.Stderr

    let run (arguments: string list) : Outcome =
        let info = ProcessStartInfo("dotnet")
        info.ArgumentList.Add binary.Value

        for argument in arguments do
            info.ArgumentList.Add argument

        info.RedirectStandardOutput <- true
        info.RedirectStandardError <- true
        info.UseShellExecute <- false

        use proc = Process.Start info
        let stdout = proc.StandardOutput.ReadToEnd()
        let stderr = proc.StandardError.ReadToEnd()
        proc.WaitForExit()

        { ExitCode = proc.ExitCode; Stdout = stdout; Stderr = stderr }

type private RequiresCliAttribute() =
    inherit FactAttribute()
    do
        base.Skip <-
            match Cli.binary with
            | Some _ -> null
            | None -> "the strata binary was not found next to the test assembly; build the solution first"

type private RequiresCliAndPostgresAttribute() =
    inherit FactAttribute()
    do
        base.Skip <-
            match Cli.binary, Cli.connectionString with
            | Some _, Some _ -> null
            | None, _ -> "the strata binary was not found next to the test assembly; build the solution first"
            | _, None ->
                "STRATA_TEST_PG not set; live PostgreSQL integration test skipped. \
                 Build the fixture with scripts/test-fixture.sh and set the connection string it prints."

// ---- a project on disk ------------------------------------------------------

let private project (files: (string * string) list) (body: string -> unit) =
    let root = Path.Combine(Path.GetTempPath(), "strata-cli-" + Guid.NewGuid().ToString("N"))

    try
        // Created even with no files: a command that writes into the root must
        // find it there, and `keygen` used to ABORT rather than report when it
        // did not.
        Directory.CreateDirectory root |> ignore

        for relative, contents in files do
            let path = Path.Combine(root, relative)
            Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
            File.WriteAllText(path, contents)

        body root
    finally
        try Directory.Delete(root, true) with _ -> ()

let private manifest (includes: string list) =
    "{\"include\":["
    + (includes |> List.map (fun i -> "\"" + i + "\"") |> String.concat ",")
    + "]}"

let private wellFormed =
    [ "strata.json", manifest [ "schema/cli/tables/thing.sql" ]
      "schema/cli/tables/thing.sql", "CREATE TABLE cli.thing (id bigint PRIMARY KEY, label text NOT NULL);" ]

/// A scratch database with the schema the project declares, and nothing in it.
let private database (body: string -> unit) =
    let name = "strata_cli_" + Guid.NewGuid().ToString("N").Substring(0, 10)
    let builder = NpgsqlConnectionStringBuilder(Cli.connectionString.Value)
    let admin = builder.ConnectionString

    let exec (connection: string) (sql: string) =
        use c = new NpgsqlConnection(connection)
        c.Open()
        use command = new NpgsqlCommand(sql, c)
        command.ExecuteNonQuery() |> ignore

    // A schema in the shared fixture database rather than a new database: the
    // test role deliberately is not a superuser, and three other tests depend on
    // that.
    exec admin (sprintf "DROP SCHEMA IF EXISTS cli CASCADE; CREATE SCHEMA cli")
    ignore name

    try
        body admin
    finally
        try exec admin "DROP SCHEMA IF EXISTS cli CASCADE" with _ -> ()

// ---- commands that need no database -----------------------------------------

[<RequiresCli>]
let ``help exits 0 and names every command`` () =
    // The help text is the only description of the tool most people read, so a
    // command that ships without a line here effectively did not ship.
    let outcome = Cli.run [ "--help" ]
    Assert.Equal(0, outcome.ExitCode)

    for command in
        [ "init"; "add"; "sync"; "compile"; "deploy"; "drift"; "validate"; "keygen"; "sign"; "plan"; "apply" ] do
        Assert.Contains(command, outcome.Stdout)

[<RequiresCli>]
let ``a command that needs a connection and has none exits 2`` () =
    let outcome = Cli.run [ "plan"; "--project"; "." ]
    Assert.Equal(2, outcome.ExitCode)
    Assert.Contains("connection", outcome.Output)

[<RequiresCli>]
let ``init writes a manifest and exits 0`` () =
    project
        [ "schema/cli/tables/thing.sql", "CREATE TABLE cli.thing (id bigint PRIMARY KEY);" ]
        (fun root ->
            let outcome = Cli.run [ "init"; "--project"; root ]
            Assert.Equal(0, outcome.ExitCode)
            Assert.True(File.Exists(Path.Combine(root, "strata.json")))
            Assert.Contains("schema/cli/tables/thing.sql", File.ReadAllText(Path.Combine(root, "strata.json"))))

[<RequiresCli>]
let ``init refuses to overwrite an existing manifest`` () =
    project wellFormed (fun root ->
        let outcome = Cli.run [ "init"; "--project"; root ]
        Assert.Equal(2, outcome.ExitCode)
        Assert.Contains("already exists", outcome.Output))

[<RequiresCli>]
let ``add takes the path and not the value of --project`` () =
    // The wiring defect this file exists for. Positional arguments were
    // "everything not starting with --", so the directory after `--project`
    // survived the filter and `add` tried to add it as an object file.
    project wellFormed (fun root ->
        File.WriteAllText(
            Path.Combine(root, "schema/cli/tables/second.sql"),
            "CREATE TABLE cli.second (id bigint PRIMARY KEY);")

        let outcome = Cli.run [ "add"; "schema/cli/tables/second.sql"; "--project"; root ]
        Assert.Equal(0, outcome.ExitCode)

        let written = File.ReadAllText(Path.Combine(root, "strata.json"))
        Assert.Contains("schema/cli/tables/second.sql", written)
        // The directory must not have been written as an object file.
        Assert.DoesNotContain(root, written))

[<RequiresCli>]
let ``add, sync and init --force leave a manifest they cannot read as it was`` () =
    // Reading it as empty and writing it back would drop every file and rule.
    let unreadable =
        [ """{ "include": ["schema/cli/tables/t.sql"], "invariants": ["noGrantsToPublic"], }"""
          """{ "include": ["schema/cli/tables/t.sql", 7], "invariants": ["noGrantsToPublic"] }"""
          """{ "include": "schema/cli/tables/t.sql", "invariants": ["noGrantsToPublic"] }"""
          """{ "include": ["schema/cli/tables/t.sql"], "invariant": ["noGrantsToPublic"] }"""
          """["schema/cli/tables/t.sql"]""" ]

    for text in unreadable do
        project wellFormed (fun root ->
            let path = Path.Combine(root, "strata.json")
            File.WriteAllText(path, text)
            File.WriteAllText(
                Path.Combine(root, "schema/cli/tables/second.sql"),
                "CREATE TABLE cli.second (id bigint PRIMARY KEY);")

            for arguments in
                [ [ "add"; "schema/cli/tables/second.sql"; "--project"; root ]
                  [ "sync"; "--project"; root; "--confirm" ]
                  [ "init"; "--project"; root; "--force" ] ] do
                let outcome = Cli.run arguments
                Assert.Equal(text, File.ReadAllText path)
                Assert.Equal(2, outcome.ExitCode)
                Assert.Contains("strata.json", outcome.Stderr))

[<RequiresCli>]
let ``sync refuses a schema root that is not there instead of unlisting every file`` () =
    project wellFormed (fun root ->
        let path = Path.Combine(root, "strata.json")
        let text = """{ "schemaRoot": "scheme", "include": ["schema/cli/tables/thing.sql"] }"""
        File.WriteAllText(path, text)

        let outcome = Cli.run [ "sync"; "--project"; root; "--confirm" ]
        Assert.Equal(text, File.ReadAllText path)
        Assert.Equal(2, outcome.ExitCode)
        Assert.Contains("no schema directory", outcome.Stderr))

[<RequiresCli>]
let ``init --force keeps the settings of a manifest it can read`` () =
    project wellFormed (fun root ->
        let path = Path.Combine(root, "strata.json")
        File.WriteAllText(path, """{ "include": ["gone.sql"], "invariants": ["noGrantsToPublic"] }""")

        let outcome = Cli.run [ "init"; "--project"; root; "--force" ]
        Assert.Equal(0, outcome.ExitCode)
        Assert.Contains("noGrantsToPublic", File.ReadAllText path)
        Assert.Contains("thing.sql", File.ReadAllText path))

[<RequiresCli>]
let ``sync shows what it would do and writes nothing without --confirm`` () =
    project wellFormed (fun root ->
        File.WriteAllText(
            Path.Combine(root, "schema/cli/tables/dropped_in.sql"),
            "CREATE TABLE cli.dropped_in (id bigint PRIMARY KEY);")

        let before = File.ReadAllText(Path.Combine(root, "strata.json"))
        let outcome = Cli.run [ "sync"; "--project"; root ]

        Assert.Equal(2, outcome.ExitCode)
        Assert.Contains("dropped_in.sql", outcome.Stdout)
        Assert.Equal(before, File.ReadAllText(Path.Combine(root, "strata.json")))

        let confirmed = Cli.run [ "sync"; "--project"; root; "--confirm" ]
        Assert.Equal(0, confirmed.ExitCode)
        Assert.Contains("dropped_in.sql", File.ReadAllText(Path.Combine(root, "strata.json"))))

[<RequiresCli>]
let ``keygen writes a key pair and needs no connection`` () =
    project [] (fun root ->
        let privatePath = Path.Combine(root, "k.pem")
        let publicPath = Path.Combine(root, "k.pub")
        let outcome = Cli.run [ "keygen"; "--key"; privatePath; "--public-key"; publicPath ]

        Assert.Equal(0, outcome.ExitCode)
        Assert.Contains("PRIVATE KEY", File.ReadAllText privatePath)
        Assert.Contains("PUBLIC KEY", File.ReadAllText publicPath)
        // The guarantee depends entirely on who can read the key, so the command
        // has to say so rather than let an operator infer otherwise.
        Assert.Contains("forge", outcome.Stdout))

// ---- the compile / deploy / drift chain -------------------------------------

[<RequiresCliAndPostgres>]
let ``compile writes an artifact and exits 0`` () =
    database (fun connection ->
        project wellFormed (fun root ->
            let artifact = Path.Combine(root, "out.strata")
            let outcome = Cli.run [ "compile"; "--project"; root; "--connection"; connection; "--out"; artifact ]

            Assert.Equal(0, outcome.ExitCode)
            Assert.True(File.Exists artifact)))

[<RequiresCliAndPostgres>]
let ``compile refuses a project it cannot read whole, and writes nothing`` () =
    // The asymmetry with `plan`, as a contract rather than a paragraph: an
    // artifact is a CLAIM that the project was read whole.
    database (fun connection ->
        project
            [ "strata.json", manifest [ "schema/cli/tables/broken.sql" ]
              "schema/cli/tables/broken.sql", "CREATE TABL cli.broken (id bigint);" ]
            (fun root ->
                let artifact = Path.Combine(root, "out.strata")
                let outcome = Cli.run [ "compile"; "--project"; root; "--connection"; connection; "--out"; artifact ]

                Assert.Equal(1, outcome.ExitCode)
                Assert.False(File.Exists artifact)
                Assert.Contains("broken.sql", outcome.Output)))

/// A table, and a role that reaches it by the grant given.
let private reachedBy (roles: string) (grant: string) =
    [ "strata.json",
      sprintf
          "{\"include\":[\"schema/cli/tables/thing.sql\",\"schema/cli/routines/things.sql\",\"schema/cli/grants/role.sql\"],\"invariants\":[\"applicationRolesHoldNoTablePrivileges\"]%s}"
          roles
      "schema/cli/tables/thing.sql", "CREATE TABLE cli.thing (id bigint PRIMARY KEY, label text NOT NULL);"
      "schema/cli/routines/things.sql",
      "CREATE FUNCTION cli.things() RETURNS bigint LANGUAGE sql STABLE SECURITY DEFINER SET search_path = cli, pg_temp AS $$ SELECT count(*) FROM cli.thing $$;"
      "schema/cli/grants/role.sql", grant ]

[<RequiresCliAndPostgres>]
let ``compile refuses an application role with privileges on a table, and accepts one with a routine`` () =
    let role = ",\"applicationRoles\":[\"strata_awkward_role\"]"
    let direct = "GRANT SELECT, INSERT, UPDATE, DELETE ON cli.thing TO strata_awkward_role;"
    let routine = "GRANT EXECUTE ON FUNCTION cli.things() TO strata_awkward_role;"

    database (fun connection ->
        let compile (files: (string * string) list) (expected: int) (said: string list) =
            project files (fun root ->
                let artifact = Path.Combine(root, "out.strata")
                let outcome = Cli.run [ "compile"; "--project"; root; "--connection"; connection; "--out"; artifact ]
                Assert.True((outcome.ExitCode = expected), outcome.Output)
                Assert.Equal((expected = 0), File.Exists artifact)

                for text in said do
                    Assert.Contains(text, outcome.Output))

        compile (reachedBy role direct) 1 [ "cli.thing"; "strata_awkward_role"; "applicationRolesHoldNoTablePrivileges" ]
        compile (reachedBy role routine) 0 []
        // The rule without its roles would check nothing, and says so.
        compile (reachedBy "" direct) 1 [ "strata.json"; "applicationRoles" ])

[<RequiresCliAndPostgres>]
let ``the same project compiles to the same bytes twice`` () =
    // NFR-001, and the precondition for signing an artifact at all.
    database (fun connection ->
        project wellFormed (fun root ->
            let first = Path.Combine(root, "first.strata")
            let second = Path.Combine(root, "second.strata")

            Assert.Equal(0, (Cli.run [ "compile"; "--project"; root; "--connection"; connection; "--out"; first ]).ExitCode)
            Assert.Equal(0, (Cli.run [ "compile"; "--project"; root; "--connection"; connection; "--out"; second ]).ExitCode)
            Assert.Equal(File.ReadAllText first, File.ReadAllText second)))

[<RequiresCliAndPostgres>]
let ``apply refuses a project that breaks a rule it declares, as compile does`` () =
    let keyless =
        [ "strata.json", "{\"include\":[\"schema/cli/tables/loose.sql\"],\"invariants\":[\"everyTableHasAPrimaryKey\"]}"
          "schema/cli/tables/loose.sql", "CREATE TABLE cli.loose (id bigint NOT NULL);" ]

    database (fun connection ->
        project keyless (fun root ->
            let planned = Cli.run [ "plan"; "--project"; root; "--connection"; connection ]
            Assert.True((planned.ExitCode = 0), planned.Output)
            Assert.Contains("everyTableHasAPrimaryKey", planned.Output)

            let applied = Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm"; "--approve" ]
            Assert.True((applied.ExitCode = 1), applied.Output)
            Assert.Contains("Nothing was applied", applied.Output)

            use c = new NpgsqlConnection(connection)
            c.Open()
            use command = new NpgsqlCommand("SELECT to_regclass('cli.loose') IS NULL", c)
            Assert.True(command.ExecuteScalar() :?> bool)))

[<RequiresCliAndPostgres>]
let ``apply refuses rules asked for wrongly, as compile does`` () =
    // Each project grants a role the table outright and believes a rule forbids
    // it. A warning followed by a deployment is the rule being off.
    let asking (rules: string) (roles: string) (grantee: string) =
        [ "strata.json",
          sprintf
              "{\"include\":[\"schema/cli/tables/thing.sql\",\"schema/cli/grants/role.sql\"],\"invariants\":[%s]%s}"
              rules
              roles
          "schema/cli/tables/thing.sql", "CREATE TABLE cli.thing (id bigint PRIMARY KEY);"
          "schema/cli/grants/role.sql", sprintf "GRANT SELECT ON cli.thing TO %s;" grantee ]

    let roleRule = "\"applicationRolesHoldNoTablePrivileges\""
    let named role = sprintf ",\"applicationRoles\":[\"%s\"]" role

    let misasked =
        [ asking "\"noGrantToPublic\"" "" "PUBLIC", "'noGrantToPublic'"
          asking roleRule (named "strata_awkward_rol") "strata_awkward_role", "'strata_awkward_rol'"
          asking roleRule "" "strata_awkward_role", "it would check nothing"
          asking "" (named "strata_awkward_role") "strata_awkward_role", "does not declare the invariant" ]

    database (fun connection ->
        for files, reason in misasked do
            project files (fun root ->
                let run command flags = Cli.run ([ command; "--project"; root; "--connection"; connection ] @ flags)

                // `plan` still reports and carries on: a person is reading it.
                let planned = run "plan" []
                Assert.Contains(reason, planned.Output)
                Assert.Contains("creates cli.thing", planned.Output)

                let compiled = run "compile" [ "--out"; Path.Combine(root, "out.strata") ]
                Assert.True((compiled.ExitCode = 1), compiled.Output)

                let applied = run "apply" [ "--confirm"; "--approve" ]
                Assert.True((applied.ExitCode = 1), applied.Output)
                Assert.Contains(reason, applied.Output)
                Assert.Contains("Nothing was applied", applied.Output)

                use c = new NpgsqlConnection(connection)
                c.Open()
                use command = new NpgsqlCommand("SELECT to_regclass('cli.thing') IS NULL", c)
                Assert.True(command.ExecuteScalar() :?> bool)))

[<RequiresCliAndPostgres>]
let ``apply refuses an application role that may write through a view`` () =
    let through (privileges: string) =
        [ "strata.json",
          "{\"include\":[\"schema/cli/tables/thing.sql\",\"schema/cli/views/thing_v.sql\",\"schema/cli/grants/role.sql\"],\"invariants\":[\"applicationRolesHoldNoTablePrivileges\"],\"applicationRoles\":[\"strata_awkward_role\"]}"
          "schema/cli/tables/thing.sql", "CREATE TABLE cli.thing (id bigint PRIMARY KEY);"
          "schema/cli/views/thing_v.sql", "CREATE VIEW cli.thing_v AS SELECT id FROM cli.thing;"
          "schema/cli/grants/role.sql", sprintf "GRANT %s ON cli.thing_v TO strata_awkward_role;" privileges ]

    database (fun connection ->
        let apply (files: (string * string) list) (expected: int) (said: string) =
            project files (fun root ->
                let outcome =
                    Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm"; "--approve" ]

                Assert.True((outcome.ExitCode = expected), outcome.Output)
                Assert.Contains(said, outcome.Output))

        apply (through "SELECT, DELETE") 1 "cli.thing_v: grants DELETE on a view to strata_awkward_role"
        apply (through "SELECT") 0 "Applied")

/// strata#39's table: six named CHECKs declared out of name order.
let private manyChecks =
    [ "strata.json", manifest [ "schema/cli/tables/item.sql" ]
      "schema/cli/tables/item.sql",
      "CREATE TABLE cli.item (\n\
           id bigint GENERATED ALWAYS AS IDENTITY,\n\
           kind text NOT NULL, code text NOT NULL, route text, status integer, ref text NOT NULL, owner text,\n\
           CONSTRAINT item_pkey PRIMARY KEY (id),\n\
           CONSTRAINT item_kind_size CHECK (char_length(kind) BETWEEN 1 AND 200),\n\
           CONSTRAINT item_code_size CHECK (char_length(code) BETWEEN 1 AND 100),\n\
           CONSTRAINT item_route_size CHECK (route IS NULL OR char_length(route) <= 200),\n\
           CONSTRAINT item_status_range CHECK (status IS NULL OR status BETWEEN 100 AND 599),\n\
           CONSTRAINT item_ref_size CHECK (char_length(ref) BETWEEN 1 AND 100),\n\
           CONSTRAINT item_owner_size CHECK (owner IS NULL OR char_length(owner) <= 100)\n\
       );" ]

[<RequiresCliAndPostgres>]
let ``a table's checks compile to the same bytes whichever plan the server picks`` () =
    // strata#39. The checks were read from pg_constraint with no ORDER BY, so
    // their order was whatever scan the planner chose: an index scan returns
    // them by name, a sequential scan in declaration order. About one compile
    // in twenty differed. Repeating a compile only finds that by luck, so this
    // also pins the planner each way through the connection's own settings:
    // both scans must give the bytes the unpinned compiles give.
    database (fun connection ->
        project manyChecks (fun root ->
            let compile (index: int) (settings: string) =
                let out = Path.Combine(root, sprintf "c%d.strata" index)
                let target = if settings = "" then connection else connection + ";Options=" + settings
                let outcome = Cli.run [ "compile"; "--project"; root; "--connection"; target; "--out"; out ]
                Assert.True((outcome.ExitCode = 0), outcome.Output)
                File.ReadAllBytes out

            let builds =
                [ "-c enable_indexscan=off -c enable_bitmapscan=off"
                  "-c enable_seqscan=off"
                  ""; ""; ""; ""; "" ]
                |> List.mapi compile

            let distinct = builds |> List.map Convert.ToBase64String |> List.distinct
            Assert.Equal(1, List.length distinct)))

/// Two tables in the same schema; `withNote` lists the ones that gain a
/// `note text NOT NULL` column with no default.
let private requiredColumn (withNote: string list) =
    let table name =
        sprintf
            "CREATE TABLE cli.%s (id bigint PRIMARY KEY, name text NOT NULL%s);"
            name
            (if List.contains name withNote then ", note text NOT NULL" else "")

    [ "strata.json", manifest [ "schema/cli/tables/filled.sql"; "schema/cli/tables/vacant.sql" ]
      "schema/cli/tables/filled.sql", table "filled"
      "schema/cli/tables/vacant.sql", table "vacant" ]

[<RequiresCliAndPostgres>]
let ``adding a NOT NULL column with no default requires approval, and fails safely on a table with rows`` () =
    // strata#40. It was ALLOW, so the gate waved through a statement that
    // PostgreSQL refuses (23502) on any table holding a row. Strata does not
    // read data, so the verdict cannot depend on the rows: an empty table (the
    // control) and a populated one are classified alike, and the approver is
    // told what to check, as for a new CHECK.
    database (fun connection ->
        use c = new NpgsqlConnection(connection)

        let scalar (sql: string) =
            if c.State <> Data.ConnectionState.Open then c.Open()
            use command = new NpgsqlCommand(sql, c)
            command.ExecuteScalar() |> string

        let hasNote table =
            scalar (sprintf "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'cli' AND table_name = '%s' AND column_name = 'note'" table)

        project (requiredColumn []) (fun root ->
            let applied = Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm" ]
            Assert.True((applied.ExitCode = 0), applied.Output))

        scalar "INSERT INTO cli.filled (id, name) VALUES (1, 'a'), (2, 'b'), (3, 'c') RETURNING 0" |> ignore

        // The control: the empty table.
        project (requiredColumn [ "vacant" ]) (fun root ->
            let planned = Cli.run [ "plan"; "--project"; root; "--connection"; connection ]
            Assert.Equal(2, planned.ExitCode)
            Assert.Contains("gate verdict REQUIRES-APPROVAL", planned.Stdout)
            Assert.Contains("add-required-column cli.vacant.note", planned.Stdout)

            let unapproved = Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm" ]
            Assert.Equal(2, unapproved.ExitCode)
            Assert.Equal("0", hasNote "vacant")

            let approved = Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm"; "--approve" ]
            Assert.True((approved.ExitCode = 0), approved.Output)
            Assert.Equal("1", hasNote "vacant"))

        // The populated table: classified the same way, and approving it does
        // not make it succeed — the plan rolls back whole.
        project (requiredColumn [ "vacant"; "filled" ]) (fun root ->
            let planned = Cli.run [ "plan"; "--project"; root; "--connection"; connection ]
            Assert.Equal(2, planned.ExitCode)
            Assert.Contains("gate verdict REQUIRES-APPROVAL", planned.Stdout)
            Assert.Contains("add-required-column cli.filled.note", planned.Stdout)

            let unapproved = Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm" ]
            Assert.Equal(2, unapproved.ExitCode)

            let approved = Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm"; "--approve" ]
            Assert.Equal(1, approved.ExitCode)
            Assert.Contains("23502", approved.Output)
            Assert.Contains("ROLLED BACK", approved.Stdout)
            Assert.Equal("0", hasNote "filled")
            Assert.Equal("3", scalar "SELECT count(*) FROM cli.filled")))

[<RequiresCliAndPostgres>]
let ``deploy applies an artifact with the project deleted, and drift then reports a match`` () =
    // The guarantee, as a test rather than a paragraph: deploy reads the
    // artifact and nothing else.
    database (fun connection ->
        let artifact = Path.Combine(Path.GetTempPath(), "strata-cli-" + Guid.NewGuid().ToString("N") + ".strata")

        try
            project wellFormed (fun root ->
                Assert.Equal(
                    0,
                    (Cli.run [ "compile"; "--project"; root; "--connection"; connection; "--out"; artifact ]).ExitCode))

            // The project directory is gone by here: `project` deleted it.
            let deployed =
                Cli.run [ "deploy"; "--artifact"; artifact; "--connection"; connection; "--confirm" ]

            Assert.Equal(0, deployed.ExitCode)

            let drifted = Cli.run [ "drift"; "--artifact"; artifact; "--connection"; connection ]
            Assert.Equal(0, drifted.ExitCode)
            Assert.Contains("NO DRIFT", drifted.Stdout)
        finally
            try File.Delete artifact with _ -> ())

/// A project shaped like a real application's, which `apply` could not
/// deploy AT ALL before: an extension placed in the project's own schema, an
/// array column, a partial unique index, a descending index, and a function
/// returning a view's rows whose file sorts ahead of the view's.
let private applicationShaped =
    let files =
        [ "schema/cli/extensions/uuid_ossp.sql", "CREATE EXTENSION \"uuid-ossp\" WITH SCHEMA cli;"
          "schema/cli/tables/account.sql",
          "CREATE TABLE cli.account (id uuid PRIMARY KEY DEFAULT cli.uuid_generate_v4(), owner_id uuid NOT NULL, kind text NOT NULL, tags text[], created_at timestamptz NOT NULL DEFAULT now());"
          "schema/cli/indexes/account_single_self.sql",
          "CREATE UNIQUE INDEX account_single_self ON cli.account (owner_id) WHERE kind = 'self';"
          "schema/cli/indexes/account_newest.sql", "CREATE INDEX account_newest ON cli.account (created_at DESC);"
          "schema/cli/views/self_account.sql",
          "CREATE VIEW cli.self_account AS SELECT id, owner_id, tags FROM cli.account WHERE kind = 'self';"
          "schema/cli/routines/a_self_accounts.sql",
          "CREATE FUNCTION cli.a_self_accounts(p_owner uuid) RETURNS SETOF cli.self_account LANGUAGE sql STABLE AS $$ SELECT * FROM cli.self_account WHERE owner_id = p_owner $$;"
          "schema/cli/routines/tagged.sql",
          "CREATE FUNCTION cli.tagged(p_tags text[]) RETURNS bigint LANGUAGE sql STABLE AS $$ SELECT count(*) FROM cli.account WHERE tags && p_tags $$;" ]

    ("strata.json", manifest (files |> List.map fst)) :: files

/// A table documented with `COMMENT ON` in its own file, as a project writes it.
let private documented (tableComment: string) (columnComment: string option) =
    let table =
        [ Some "CREATE TABLE cli.note (id bigint PRIMARY KEY, body text NOT NULL);"
          Some(sprintf "COMMENT ON TABLE cli.note IS '%s';" (tableComment.Replace("'", "''")))
          columnComment |> Option.map (fun c -> sprintf "COMMENT ON COLUMN cli.note.body IS '%s';" (c.Replace("'", "''"))) ]
        |> List.choose id
        |> String.concat "\n"

    [ "strata.json", manifest [ "schema/cli/tables/note.sql" ]
      "schema/cli/tables/note.sql", table ]

[<RequiresCliAndPostgres>]
let ``declared comments are deployed, converge, and a change to one is planned and applied`` () =
    database (fun connection ->
        let descriptionOf (sql: string) =
            use c = new NpgsqlConnection(connection)
            c.Open()
            use command = new NpgsqlCommand(sql, c)
            command.ExecuteScalar() |> string

        let tableComment () = descriptionOf "SELECT obj_description('cli.note'::regclass, 'pg_class')"
        let columnComment () = descriptionOf "SELECT col_description('cli.note'::regclass, 2)"

        project (documented "One row per note — café" (Some "It's the text")) (fun root ->
            let applied = Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm"; "--approve" ]
            Assert.True((applied.ExitCode = 0), applied.Output)
            Assert.Equal("One row per note — café", tableComment ())
            Assert.Equal("It's the text", columnComment ())

            let replanned = Cli.run [ "plan"; "--project"; root; "--connection"; connection ]
            Assert.True((replanned.ExitCode = 0), replanned.Output)
            Assert.Contains("PLAN: 0 change(s)", replanned.Stdout))

        // The same project with the table's comment edited and the column's
        // taken out: one set, and one removal that waits for --allow-drops.
        project (documented "One row per note, edited" None) (fun root ->
            let planned = Cli.run [ "plan"; "--project"; root; "--connection"; connection ]
            Assert.Contains("set-comment        relation:cli.note", planned.Stdout)
            Assert.Contains("pass --allow-drops to remove it", planned.Stdout)

            let applied =
                Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm"; "--approve"; "--allow-drops" ]

            Assert.True((applied.ExitCode = 0), applied.Output)
            Assert.Equal("One row per note, edited", tableComment ())
            Assert.Equal("", columnComment ())

            let replanned = Cli.run [ "plan"; "--project"; root; "--connection"; connection; "--allow-drops" ]
            Assert.True((replanned.ExitCode = 0), replanned.Output)
            Assert.Contains("PLAN: 0 change(s)", replanned.Stdout)))

// ---- redefining what an existing database already holds (strata#28) ---------

/// A table with a named CHECK over `kinds`, a routine whose file opens with a
/// comment and says CREATE OR REPLACE, as Helix writes them, and optionally a
/// view that calls the routine.
let private redefinable (kinds: string list) (body: string) (returns: string) (withView: bool) =
    let files =
        [ "schema/cli/tables/event.sql",
          sprintf
              "CREATE TABLE cli.event (id bigint PRIMARY KEY, kind text NOT NULL, CONSTRAINT kind_check CHECK (kind IN (%s)));"
              (kinds |> List.map (sprintf "'%s'") |> String.concat ", ")
          "schema/cli/routines/describe.sql",
          sprintf
              "-- Catalog comment kept as a SQL comment.\nCREATE OR REPLACE FUNCTION cli.describe(p_id bigint)\n RETURNS %s\n LANGUAGE plpgsql\nAS $function$\nBEGIN\n    RETURN %s;\nEND;\n$function$;"
              returns
              body ]
        @ (if withView then [ "schema/cli/views/described.sql", "CREATE VIEW cli.described AS SELECT id, cli.describe(id) AS d FROM cli.event;" ] else [])

    ("strata.json", manifest (files |> List.map fst)) :: files

[<RequiresCliAndPostgres>]
let ``a widened CHECK and a redefined routine apply to an existing database and converge`` () =
    database (fun connection ->
        use c = new NpgsqlConnection(connection)

        let scalar (sql: string) =
            if c.State <> Data.ConnectionState.Open then c.Open()
            use command = new NpgsqlCommand(sql, c)
            command.ExecuteScalar() |> string

        let applyAndConverge root (extra: string list) =
            let applied = Cli.run ([ "apply"; "--project"; root; "--connection"; connection; "--confirm"; "--approve" ] @ extra)
            Assert.True((applied.ExitCode = 0), applied.Output)
            let replanned = Cli.run ([ "plan"; "--project"; root; "--connection"; connection ] @ extra)
            Assert.True((replanned.ExitCode = 0), replanned.Output)
            Assert.Contains("PLAN: 0 change(s)", replanned.Stdout)
            applied

        project (redefinable [ "login"; "logout" ] "'v1 ' || p_id" "text" false) (fun root ->
            applyAndConverge root [] |> ignore
            scalar "INSERT INTO cli.event VALUES (1, 'login'), (2, 'logout') RETURNING 0" |> ignore)

        // Both changes Strata 0.1.0 refused on this database.
        project (redefinable [ "login"; "logout"; "export" ] "'v2 ' || p_id" "text" false) (fun root ->
            let planned = Cli.run [ "plan"; "--project"; root; "--connection"; connection ]
            Assert.Contains("replace-check      cli.event kind_check", planned.Stdout)
            Assert.Contains("replace-routine    cli.describe", planned.Stdout)
            Assert.DoesNotContain("unclassified", planned.Stdout)

            let applied = applyAndConverge root []
            Assert.Contains("NOT VALID", applied.Stdout)
            Assert.Contains("VALIDATE CONSTRAINT", applied.Stdout)
            Assert.Equal("v2 1", scalar "SELECT cli.describe(1)")
            Assert.Equal("3", scalar "INSERT INTO cli.event VALUES (3, 'export') RETURNING id"))

        // A narrowing that a stored row violates fails VALIDATE, and the plan
        // rolls back whole: the constraint the database had is still there.
        project (redefinable [ "login"; "export" ] "'v2 ' || p_id" "text" false) (fun root ->
            let applied = Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm"; "--approve" ]
            Assert.Equal(1, applied.ExitCode)
            Assert.Contains("ROLLED BACK", applied.Stdout)
            Assert.Contains("'logout'", scalar "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'cli.event'::regclass AND conname = 'kind_check'")))

[<RequiresCliAndPostgres>]
let ``a routine whose return type changed is dropped and created only with --allow-drops and nothing depending on it`` () =
    database (fun connection ->
        use c = new NpgsqlConnection(connection)

        let scalar (sql: string) =
            if c.State <> Data.ConnectionState.Open then c.Open()
            use command = new NpgsqlCommand(sql, c)
            command.ExecuteScalar() |> string

        let kinds = [ "login" ]

        project (redefinable kinds "p_id::text" "text" false) (fun root ->
            let applied = Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm"; "--approve" ]
            Assert.True((applied.ExitCode = 0), applied.Output))

        project (redefinable kinds "p_id * 2" "bigint" false) (fun root ->
            // The server refuses CREATE OR REPLACE for a new return type, and
            // the plan says so instead of proposing a statement that fails.
            let planned = Cli.run [ "plan"; "--project"; root; "--connection"; connection ]
            Assert.Contains("cannot change return type of existing function", planned.Stdout)
            Assert.Contains("needs --allow-drops", planned.Stdout)

            let applied = Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm"; "--approve"; "--allow-drops" ]
            Assert.True((applied.ExitCode = 0), applied.Output)
            Assert.Contains("DROP ROUTINE \"cli\".\"describe\"(bigint)", applied.Stdout)
            Assert.Equal("bigint", scalar "SELECT pg_typeof(cli.describe(21))::text")
            Assert.Equal("42", scalar "SELECT cli.describe(21)")

            let replanned = Cli.run [ "plan"; "--project"; root; "--connection"; connection; "--allow-drops" ]
            Assert.True((replanned.ExitCode = 0), replanned.Output)
            Assert.Contains("PLAN: 0 change(s)", replanned.Stdout))

        // A view now calls it. Dropping the routine would take the view with
        // it or fail, so the drop is not proposed, and the view is named.
        project (redefinable kinds "p_id * 2" "bigint" true) (fun root ->
            let applied = Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm"; "--approve" ]
            Assert.True((applied.ExitCode = 0), applied.Output))

        project (redefinable kinds "p_id::numeric" "numeric" true) (fun root ->
            let planned = Cli.run [ "plan"; "--project"; root; "--connection"; connection; "--allow-drops" ]
            Assert.Contains("[has-dependents]", planned.Stdout)
            Assert.Contains("view cli.described", planned.Stdout)
            Assert.DoesNotContain("DROP ROUTINE", planned.Stdout)))

/// One table and one partial index on it, with the predicate given.
let private partiallyIndexed (predicate: string) =
    [ "strata.json", manifest [ "schema/cli/tables/ticket.sql"; "schema/cli/indexes/open_ticket.sql" ]
      "schema/cli/tables/ticket.sql", "CREATE TABLE cli.ticket (id bigint PRIMARY KEY, status text NOT NULL);"
      "schema/cli/indexes/open_ticket.sql", sprintf "CREATE INDEX open_ticket ON cli.ticket (id) WHERE %s;" predicate ]

[<RequiresCliAndPostgres>]
let ``a partial index's predicate is compared by content, so an edited one is a difference`` () =
    database (fun connection ->
        project (partiallyIndexed "status = 'open'") (fun root ->
            let applied = Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm"; "--approve" ]
            Assert.True((applied.ExitCode = 0), applied.Output)

            // Converged, and converged on CONTENT: the server's rendering of the
            // declared predicate matched the deployed one, so nothing about the
            // index is left disclosed as compared by presence only.
            let replanned = Cli.run [ "plan"; "--project"; root; "--connection"; connection ]
            Assert.True((replanned.ExitCode = 0), replanned.Output)
            Assert.Contains("PLAN: 0 change(s)", replanned.Stdout)
            Assert.DoesNotContain("only its PRESENCE was compared", replanned.Stdout))

        // Same index, same columns, a different predicate. Compared by presence
        // this read as converged.
        project (partiallyIndexed "status = 'closed'") (fun root ->
            let planned = Cli.run [ "plan"; "--project"; root; "--connection"; connection ]
            Assert.DoesNotContain("PLAN: 0 change(s)", planned.Stdout)
            Assert.Contains("where (status = 'closed'::text)", planned.Stdout)
            Assert.Contains("where (status = 'open'::text)", planned.Stdout)))

[<RequiresCliAndPostgres>]
let ``an application-shaped project applies to an empty schema, converges, and keeps every index's shape`` () =
    database (fun connection ->
        project applicationShaped (fun root ->
            let applied = Cli.run [ "apply"; "--project"; root; "--connection"; connection; "--confirm"; "--approve" ]
            Assert.True((applied.ExitCode = 0), applied.Output)

            let replanned = Cli.run [ "plan"; "--project"; root; "--connection"; connection ]
            Assert.True((replanned.ExitCode = 0), replanned.Output)
            Assert.Contains("PLAN: 0 change(s)", replanned.Stdout)
            // Partial and descending indexes cannot be compared by content, and
            // the plan says so rather than calling them matched.
            Assert.Contains("only its PRESENCE was compared", replanned.Stdout)

            use c = new NpgsqlConnection(connection)
            c.Open()

            let scalar (sql: string) =
                use command = new NpgsqlCommand(sql, c)
                command.ExecuteScalar() |> string

            Assert.Equal("cli", scalar "SELECT extnamespace::regnamespace::text FROM pg_extension WHERE extname = 'uuid-ossp'")
            Assert.Equal("text[]", scalar "SELECT format_type(atttypid, atttypmod) FROM pg_attribute WHERE attrelid = 'cli.account'::regclass AND attname = 'tags'")
            Assert.Contains("WHERE (kind = 'self'::text)", scalar "SELECT pg_get_indexdef('cli.account_single_self'::regclass)")
            Assert.Contains("created_at DESC", scalar "SELECT pg_get_indexdef('cli.account_newest'::regclass)")

            // The predicate is behaviour, not decoration: two non-self rows
            // for one owner are allowed.
            let owner = Guid.NewGuid()

            for kind in [ "caregiver"; "clinician" ] do
                use insert = new NpgsqlCommand("INSERT INTO cli.account (owner_id, kind) VALUES (@o, @k)", c)
                insert.Parameters.AddWithValue("o", owner) |> ignore
                insert.Parameters.AddWithValue("k", kind) |> ignore
                insert.ExecuteNonQuery() |> ignore))

[<RequiresCliAndPostgres>]
let ``drift exits 1 when the target has an object the artifact does not`` () =
    // Removals count as drift. Without that this reports a match on a server
    // carrying an extra table, which is the case monitoring exists for.
    database (fun connection ->
        let artifact = Path.Combine(Path.GetTempPath(), "strata-cli-" + Guid.NewGuid().ToString("N") + ".strata")

        try
            project wellFormed (fun root ->
                Assert.Equal(
                    0,
                    (Cli.run [ "compile"; "--project"; root; "--connection"; connection; "--out"; artifact ]).ExitCode)

                Assert.Equal(
                    0,
                    (Cli.run [ "deploy"; "--artifact"; artifact; "--connection"; connection; "--confirm" ]).ExitCode))

            use c = new NpgsqlConnection(connection)
            c.Open()
            use command = new NpgsqlCommand("CREATE TABLE cli.rogue (id bigint PRIMARY KEY)", c)
            command.ExecuteNonQuery() |> ignore

            let drifted = Cli.run [ "drift"; "--artifact"; artifact; "--connection"; connection ]
            Assert.Equal(1, drifted.ExitCode)
            Assert.Contains("DRIFT", drifted.Stdout)
        finally
            try File.Delete artifact with _ -> ())

[<RequiresCliAndPostgres>]
let ``deploy refuses an unsigned artifact when a signature is required`` () =
    database (fun connection ->
        project wellFormed (fun root ->
            let artifact = Path.Combine(root, "out.strata")
            let publicPath = Path.Combine(root, "k.pub")
            let privatePath = Path.Combine(root, "k.pem")

            Assert.Equal(0, (Cli.run [ "keygen"; "--key"; privatePath; "--public-key"; publicPath ]).ExitCode)

            Assert.Equal(
                0,
                (Cli.run [ "compile"; "--project"; root; "--connection"; connection; "--out"; artifact ]).ExitCode)

            let refused =
                Cli.run
                    [ "deploy"; "--artifact"; artifact; "--connection"; connection
                      "--require-signature"; "--public-key"; publicPath ]

            Assert.Equal(2, refused.ExitCode)
            Assert.Contains("not signed", refused.Output)

            Assert.Equal(0, (Cli.run [ "sign"; "--artifact"; artifact; "--key"; privatePath ]).ExitCode)

            let accepted =
                Cli.run
                    [ "deploy"; "--artifact"; artifact; "--connection"; connection
                      "--require-signature"; "--public-key"; publicPath; "--confirm" ]

            Assert.Equal(0, accepted.ExitCode)
            Assert.Contains("Signature verified", accepted.Stdout)))

[<RequiresCliAndPostgres>]
let ``deploy refuses an artifact edited after it was compiled`` () =
    database (fun connection ->
        project wellFormed (fun root ->
            let artifact = Path.Combine(root, "out.strata")

            Assert.Equal(
                0,
                (Cli.run [ "compile"; "--project"; root; "--connection"; connection; "--out"; artifact ]).ExitCode)

            File.WriteAllText(artifact, (File.ReadAllText artifact).Replace("bigint", "integer"))

            let outcome = Cli.run [ "deploy"; "--artifact"; artifact; "--connection"; connection ]
            Assert.Equal(2, outcome.ExitCode)
            Assert.Contains("integrity digest", outcome.Output)))

// ---- validating without a connection ----------------------------------------

[<RequiresCliAndPostgres>]
let ``validate against an artifact needs no connection`` () =
    // The headline of WI-0085: an editor, a pre-commit hook and a fork's pull
    // request have no credentials, and those are where the check is worth most.
    database (fun connection ->
        project wellFormed (fun root ->
            let artifact = Path.Combine(root, "out.strata")

            Assert.Equal(
                0,
                (Cli.run [ "compile"; "--project"; root; "--connection"; connection; "--out"; artifact ]).ExitCode)

            let good = Path.Combine(root, "good.sql")
            File.WriteAllText(good, "SELECT id, label FROM cli.thing;")

            let outcome = Cli.run [ "validate"; good; "--artifact"; artifact ]
            Assert.Equal(0, outcome.ExitCode)
            Assert.Contains("VALID", outcome.Stdout)

            let bad = Path.Combine(root, "bad.sql")
            File.WriteAllText(bad, "SELECT id, lable FROM cli.thing;")

            let refused = Cli.run [ "validate"; bad; "--artifact"; artifact ]
            Assert.NotEqual(0, refused.ExitCode)))

[<RequiresCli>]
let ``keygen reports a path it cannot write rather than aborting`` () =
    // Found by this harness on its first run: the command exited 134 — SIGABRT,
    // an unhandled exception — because the directory did not exist. A tool that
    // aborts instead of saying what went wrong teaches people to distrust its
    // exit codes, which is the opposite of what a test suite about exit codes is
    // for.
    let missing = Path.Combine(Path.GetTempPath(), "strata-cli-" + Guid.NewGuid().ToString("N"), "nested", "k.pem")
    let outcome = Cli.run [ "keygen"; "--key"; missing; "--public-key"; missing + ".pub" ]

    Assert.Equal(2, outcome.ExitCode)
    Assert.Contains("could not write", outcome.Stderr)
    // The Aegis boundary's safe line, not the exception: the fault code and the
    // reference that finds the record (DF-STRATA-FND-2026-0001).
    Assert.Contains("\"code\":\"STRATA.FILES.FAILURE\"", outcome.Stderr)
    Assert.Matches(@"error: Strata could not write the key pair\. .*\[AG-[0-9A-Z]{5}\]", outcome.Stderr)

[<RequiresCli>]
let ``a malformed connection string is refused with exit 2, not a crash, and is never echoed`` () =
    let outcome = Cli.run [ "inspect"; "app.customer"; "--connection"; "Host=localhost;Nonsense=1;Password=hunter2" ]
    Assert.Equal(2, outcome.ExitCode)
    Assert.Contains("not a valid PostgreSQL connection string", outcome.Stderr)
    Assert.DoesNotContain("hunter2", outcome.Output)

[<RequiresCliAndPostgres>]
let ``a database failure no adapter translated is an Aegis fault with the query's exit code`` () =
    // Right server, wrong password: the catalog adapter lets the PostgreSQL
    // error escape, and the boundary records it rather than printing it.
    let builder = NpgsqlConnectionStringBuilder(Cli.connectionString.Value)
    builder.Password <- "not-the-password-" + Guid.NewGuid().ToString("N")
    let outcome = Cli.run [ "inspect"; "app.customer"; "--connection"; builder.ConnectionString ]
    Assert.Equal(1, outcome.ExitCode)
    Assert.Contains("\"code\":\"STRATA.POSTGRES.FAILURE\"", outcome.Stderr)
    Assert.Matches(@"error: Strata could not answer the query\. PostgreSQL.*\[AG-[0-9A-Z]{5}\]", outcome.Stderr)

// ---- the Echelon repository lifecycle contract ------------------------------
//
// A Registry-driven installer (Conditor) knows only these invocations and their
// exit codes. Each property it relies on is exercised through the real binary.

let private lifecycleJson (outcome: Cli.Outcome) =
    // Exactly one JSON document on stdout.
    use document = System.Text.Json.JsonDocument.Parse outcome.Stdout
    document.RootElement.Clone()

[<RequiresCli>]
let ``version reports the contract identity as one JSON document`` () =
    let outcome = Cli.run [ "version" ]
    Assert.Equal(0, outcome.ExitCode)
    let identity = lifecycleJson outcome
    Assert.Equal("strata", identity.GetProperty("systemId").GetString())
    Assert.Equal("kemiller2002/strata", identity.GetProperty("repository").GetString())
    Assert.Equal("strata", identity.GetProperty("executable").GetString())
    Assert.Matches(@"^\d+\.\d+\.\d+", identity.GetProperty("releaseVersion").GetString())

[<RequiresCli>]
let ``init, verify, status, doctor and upgrade follow the contract and a second application changes nothing`` () =
    project [] (fun root ->
        let pin = Path.Combine(root, ".echelon", "strata.json")

        let missing = Cli.run [ "verify"; "--root"; root ]
        Assert.Equal(3, missing.ExitCode)
        Assert.False((lifecycleJson missing).GetProperty("healthy").GetBoolean())

        let init = Cli.run [ "init"; "--root"; root ]
        Assert.Equal(0, init.ExitCode)
        Assert.Equal("created", (lifecycleJson init).GetProperty("files").[0].GetProperty("outcome").GetString())
        let written = File.ReadAllText pin

        for operation in [ "verify"; "status"; "doctor" ] do
            let outcome = Cli.run [ operation; "--root"; root ]
            Assert.Equal(0, outcome.ExitCode)
            Assert.True((lifecycleJson outcome).GetProperty("healthy").GetBoolean())

        for operation in [ "init"; "upgrade" ] do
            let again = Cli.run [ operation; "--root"; root ]
            Assert.Equal(0, again.ExitCode)
            Assert.Equal("unchanged", (lifecycleJson again).GetProperty("files").[0].GetProperty("outcome").GetString())

        Assert.Equal(written, File.ReadAllText pin)
        // The project command's manifest is a different file and was not touched.
        Assert.False(File.Exists(Path.Combine(root, "strata.json"))))

[<RequiresCli>]
let ``a pin for another release fails verify with 3 and init refuses to move it`` () =
    project [ ".echelon/strata.json", """{"schemaVersion":1,"tool":"strata","installedVersion":"0.0.1","sourceCommit":null}""" ] (fun root ->
        Assert.Equal(3, (Cli.run [ "verify"; "--root"; root ]).ExitCode)
        Assert.Equal(3, (Cli.run [ "init"; "--root"; root ]).ExitCode)
        Assert.Contains("0.0.1", File.ReadAllText(Path.Combine(root, ".echelon", "strata.json"))))

[<RequiresCli>]
let ``a lifecycle invocation without an existing --root exits 2`` () =
    Assert.Equal(2, (Cli.run [ "verify" ]).ExitCode)
    let absent = Path.Combine(Path.GetTempPath(), "strata-cli-" + Guid.NewGuid().ToString("N"))
    Assert.Equal(2, (Cli.run [ "status"; "--root"; absent ]).ExitCode)
