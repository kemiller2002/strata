module Strata.Cli.Program

open System
open System.IO
open Aegis
open Strata.Semantic.Identity
open Strata.Semantic.Schema
open Strata.Semantic.AnalysisScope
open Strata.Analysis.Graph
open Strata.Analysis.Corpus
open Strata.Application
open Strata.Host.Postgres
open Strata.Host.PgParser
open Strata.Host.Files

/// Composition root. Holds no semantic decisions — it parses arguments, calls
/// the adapters, and prints what the application tier returns.

let private usage =
    """strata — semantic infrastructure for relational databases

USAGE
  strata <command> [args] --connection <connection-string> [--json]

COMMANDS
  plan [--project <dir>]           Dry run: diff the project's desired state
                                   against the live database. Exit 0 allow,
                                   1 block, 2 requires approval — and 0 when
                                   the database ALREADY MATCHES, whatever the
                                   verdict, because an empty plan from a diff
                                   is convergence rather than a problem.
  init [--project <dir>]           Write strata.json from the .sql files under
       [--from-tree] [--force]     the schema root, and print every one so a
                                   human reads the list once. Refuses to
                                   overwrite an existing manifest without
                                   --force; `sync` is the command for a project
                                   that already has one. Needs no database.
  add <path>...                    Append paths to "include". Each must exist,
                                   sit under the schema root, and end in .sql —
                                   a manifest line for a file that is not there
                                   is one of the two errors a load raises, so
                                   writing one would be adding a known failure.
                                   Needs no database.
  sync [--project <dir>]           Reconcile strata.json with the tree. PRINTS
       [--confirm]                 every path it would add or remove and writes
                                   nothing without --confirm: a sync that
                                   silently adopts whatever is on disk is the
                                   directory walk again, and a file dropped into
                                   the tree would join the project with nobody
                                   deciding. Needs no database.
  compile [--project <dir>]        Read the project and ask a server what the
          --out <file>             DECLARED side means — view text, defaults,
                                   check and policy expressions, reference rows
                                   through the real column types — and write it
                                   all to an artifact. Never looks at a target's
                                   schema, so the connection may be any
                                   PostgreSQL of the right version. REFUSES on
                                   any file it could not read or parse: an
                                   artifact is a claim that the project was read
                                   whole, and a deployment has no source tree to
                                   check that claim against. Exit 0 compiled,
                                   1 the project is wrong, 2 unreadable.
  deploy --artifact <file>         Deploy a compiled artifact to a target.
                                   Never reads the project directory — the same
                                   bytes go to staging and to production, so
                                   "what we tested is what we shipped" is a fact
                                   about the input rather than a claim about a
                                   process. REFUSES when the target's PostgreSQL
                                   MAJOR version differs from the one that
                                   compiled the artifact: expressions in an
                                   artifact are the compiling server's
                                   rendering, and deparsing changes between
                                   majors. Same flags as apply: --confirm,
                                   --approve, --allow-drops.
  keygen --key <priv.pem>          Make a signing key pair. The private key is
         --public-key <pub.pem>    the whole of the guarantee: signing proves
                                   that whoever holds THAT FILE signed the
                                   artifact, and nothing more. An agent that can
                                   read it can forge exactly as well as you can,
                                   so where it lives is the decision that
                                   matters. Needs no database.
  sign --artifact <file>           Sign a compiled artifact in place. Needs no
       --key <priv.pem>            database.
  drift --artifact <file>          Report whether a target still matches an
                                   artifact. Read-only: needs only read access,
                                   so it runs from a monitoring host that could
                                   not deploy if it tried. Exit 0 matches, 1
                                   differs, 2 could not tell. Removals ARE
                                   counted as drift — an object the target has
                                   and the artifact does not is a difference,
                                   and drift only reports.
  apply [--project <dir>]          Execute the plan. Requires --confirm, and
                                   refuses unless the gate allows every change
                                   or --approve accepts its requires-approval
                                   findings. A block is never overridden.
  validate <file.sql>              Check every relation and column in a SQL file
          --artifact <file>        against a COMPILED ARTIFACT instead of a live
                                   database. Needs NO connection and no
                                   credentials, which is what makes it usable in
                                   an editor, a pre-commit hook, or a pull
                                   request from a fork. It also asks the better
                                   question: a query valid against the artifact
                                   and failing against production has found a
                                   stale server, not a bad query. Unqualified
                                   names resolve against the schemas the
                                   artifact manages; widen with --search-path.
  validate <file.sql>              Check every relation and column in a SQL file
                                   against the live schema. Exit 0 valid,
                                   1 provably wrong — a reference that does not
                                   exist, or SQL that does not parse —
                                   2 something could not be verified.
  check <proposed.sql>             Gate a proposed migration. Exit 0 allow,
                                   1 block, 2 requires approval.
  scope                            Print the analysis scope alone, once
  inspect <schema.object>          Describe an object
  relationships <schema.object>    Relationships touching an object
  path <schema.a> <schema.b>       Relationship path between two objects
  impact <schema.table.column>     What breaks if a column is dropped/changed
  readers <schema.object>          Sources that read an object
  writers <schema.object>          Sources that write an object

OPTIONS
  --connection <s>   PostgreSQL connection string (or set STRATA_PG)
  --corpus <dir>     Directory of .sql files to index (or set STRATA_CORPUS)
  --project <dir>    Project root: a directory of object files (default: .)
  --confirm          Required by `apply`. Without it, apply dry-runs and stops.
  --approve          Accept the gate's requires-approval findings. This is the
                     human decision the gate is asking for, so it is recorded
                     in the output: each finding is restated as approved before
                     anything runs. It NEVER overrides a block — a block is
                     known breakage, not a judgement call — and it does not
                     enable removals, which need --allow-drops as well.
  --out <file>       Where `compile` writes the artifact
  --artifact <file>  The artifact `deploy` and `validate` read
  --types            Have the server PLAN each statement, with PREPARE, inside a
                     rolled-back transaction. Catches what a reference check
                     cannot: `WHERE total = 'abc'` on a numeric column, a
                     function that has no such signature, an ambiguous column in
                     a join. Opt-in because PREPARE takes no DDL, so turning it
                     on everywhere would report most files as unverifiable and
                     teach everyone to ignore that.
  --search-path <s>  Comma-separated schemas for `validate --artifact`
  --key <file>       PEM private key, for `keygen` and `sign`
  --public-key <file>  PEM public key, for `keygen` and for verifying a
                     signature on deploy
  --require-signature  Refuse an artifact that is unsigned, or whose signature
                     does not check out against --public-key. Every compiled
                     artifact carries an unkeyed integrity digest already, which
                     catches an edited or truncated file; a SIGNATURE is what
                     resists someone who wants to change it.
  --allow-drops      Propose removals. Without it, objects present in the
                     database and absent from the project are REPORTED but
                     never proposed for dropping.
  --json             Machine-readable output (default is human-readable)
  --brief            With --json, replace the scope block with a digest. Fetch
                     the full scope once via `strata scope`. Caveats that change
                     how a result must be read are ALWAYS kept inline.

PROJECT LAYOUT
  <project>/schema/<schema>/<kind>/<name>.sql, one object per file. `kind` is
  the directory name and is yours to choose; tables/, views/, routines/,
  indexes/, triggers/, sequences/, policies/, extensions/ and grants/ are the
  conventional ones.

  Object kinds read as desired state: tables, views, materialized views,
  routines, sequences, ENUM types, DOMAINs, indexes, triggers, grants,
  row-level security policies, extensions and reference rows. A declaration
  Strata does not model is REFUSED by name rather than ignored — a composite
  type (CREATE TYPE ... AS (...)) says so and stops the compile, because a file
  that read as nothing would drop the object out of desired state in silence.

  An enum's VALUE ORDER is part of the type: PostgreSQL's comparison operators
  use it. Strata can add a value at a position; it cannot remove one or reorder
  them, because PostgreSQL cannot — there is no ALTER TYPE ... DROP VALUE at
  all. Those are reported as differences it will not act on, naming what would
  have to happen instead.

  A DOMAIN converges on its DEFAULT, its NOT NULL and its CHECK constraints,
  and a constraint added NOT VALID is VALIDATEd rather than rebuilt. Its BASE
  TYPE and COLLATION cannot change at all — PostgreSQL has no ALTER DOMAIN ...
  TYPE — and a difference in either stops every other comparison on that
  domain, because a domain's default and predicates are rendered THROUGH the
  base type and the two sides can never agree while it differs.

  strata.json is REQUIRED and lists every object file explicitly:

      {
        "include": [
          "schema/app/tables/customer.sql",
          "schema/app/grants/customer.sql"
        ],
        "invariants": ["everyTableHasAPrimaryKey"]
      }

  "invariants" are rules the project declares about ITSELF, checked at compile
  time and by `apply`, and reported as warnings by `plan`. All opt-in: turning them on by
  default would fail every existing project on upgrade, and a check everyone
  disables protects nobody. A name this build does not recognise is an ERROR,
  never a no-op — a misspelled rule that reads as "no rule" leaves a project
  believing it has a control it does not have. `compile` and `apply` refuse it.

      everyTableHasAPrimaryKey  a table with no primary key has no identity, so
                                nothing can reference or de-duplicate its rows
      noGrantsToPublic          PUBLIC includes every current and future role, so
                                a grant to it cannot be reasoned about
      everyForeignKeyIsIndexed  an unindexed foreign key makes every delete on
                                the parent scan the child, and locks while it
                                does. An index BEGINNING with the key's columns
                                counts; one that merely contains them does not.
      applicationRolesHoldNoTablePrivileges
                                a role in "applicationRoles" with any privilege on
                                a table reads or changes it past the routines
                                written to guard it. So does a write on a view,
                                which PostgreSQL carries out on the table beneath;
                                SELECT on a view passes. Needs "applicationRoles":
                                ["app_runtime"] beside "invariants". Sees declared
                                grants only: not ownership, not role membership.

  Strata owns the directory it is given. A .sql file under the schema root that
  `include` does not list FAILS the load, and so does a listed path that is not
  there. Both are errors, not warnings — a build that ignores warnings is what a
  warning is, and both have a cheap fix: list the file, or move it out. There is
  no exclude list; moving a file out of the directory is how you exclude it.

  No globs. "schema/**/*.sql" is a directory walk wearing a manifest's clothes:
  drop a file in and the build takes it.

  The managed schemas are the directory names under the schema root — there is
  no managedSchemas setting. A directory name must equal the schema name exactly
  and match [a-z_][a-z0-9_]*, so that one name works on Linux, macOS and Windows
  alike. A schema in the database with no directory is left alone and reported.
  An EMPTY schema directory is an error: a directory declaring nothing cannot be
  told from one saying its schema should be empty, and the second is authority to
  drop everything in it.

  grants/<object>.sql holds GRANT statements, on a table, view or sequence, on
  a SCHEMA, or on a function or procedure:

      GRANT USAGE ON SCHEMA ref TO app_user;
      GRANT SELECT, INSERT ON ref.account TO app_user;
      GRANT EXECUTE ON FUNCTION ref.balance(bigint) TO app_user;
      GRANT SELECT (id, email) ON ref.customer TO app_user;

  USAGE on the schema is what makes the names inside it reachable, so a project
  that grants on a table and nothing on its schema has granted nothing usable.
  A routine grant must name its argument types: without them PostgreSQL picks
  whichever overload is deployed, which is not something a file can declare.

  Declaring a grant takes ownership of THAT GRANTEE's privileges on THAT
  object — a grantee the project never names keeps what it has and is reported,
  so managing app_user cannot silently revoke a replication or monitoring role.

  Column privileges are a separate store from the table's, not a narrower view
  of it: a role with table-wide SELECT reads every column. So declaring a
  column grant claims that grantee's TABLE-wide privileges too, and a standing
  table-wide SELECT is proposed for revoking — otherwise "only these columns"
  would add access and narrow none. Another grantee is still untouched.

  extensions/<name>.sql holds a CREATE EXTENSION:

      CREATE EXTENSION pgcrypto;
      CREATE EXTENSION citext VERSION '1.6';

  A version the file does not pin is not compared: asking for the extension is
  not asking for whichever version happens to be installed. An extension is
  installed and version-updated, and NEVER dropped — citext alone owns 88
  catalog objects and DROP EXTENSION takes every one, which is more than
  anything else here removes from a single statement. An extension the project
  does not declare is reported and left alone, and so are the objects any
  extension owns.

  policies/<name>.sql holds a CREATE POLICY, and the ALTER TABLE that switches
  row-level security on:

      CREATE POLICY doc_tenant ON app.doc FOR ALL TO app_user
          USING (tenant = current_setting('app.tenant'));

      ALTER TABLE app.doc ENABLE ROW LEVEL SECURITY;

  A policy Strata declares, it creates and replaces. A policy it does NOT
  declare is reported and never dropped, --allow-drops included: dropping one
  breaks no query and loses no row, it makes rows that were hidden visible to
  whoever can read the table, and nothing records that they used to be hidden.
  That is the least recoverable mistake available, so it is the one thing drops
  do not reach — the same rule reference rows get.

  Two states are worth knowing because both look like an ordinary table, and a
  plan says which holds for every managed table: row-level security enabled
  with no policies hides every row from every role except the owner, and
  policies on a table where it is disabled restrict nothing at all.

  Switching row-level security on runs LAST in a plan, after any reference rows.
  FORCE makes policies apply to the table's own owner, so enabling it first has
  the server reject the plan's own inserts and roll the whole thing back.

  Two things about privileges are reported and never changed. Every function
  starts with EXECUTE granted to PUBLIC, so a project that does not declare
  PUBLIC is told that PUBLIC can still call its functions. And WITH GRANT
  OPTION is not modelled: a file cannot ask for it, and a grantee that already
  has it is disclosed rather than left to look like an ordinary grant.

  The <schema> directory names the schema, and Strata CREATES it if the
  database does not have it — so a project applies against an empty database.
  It never drops one: a schema holds objects, including any the project never
  declared.

  data/<table>.sql holds a reference table's ROWS, as plain INSERT statements:

      INSERT INTO ref.account_type (id, code, label) VALUES
          (1, 'checking', 'Checking'),
          (2, 'savings',  'Savings');

  Those rows are diffed like any other declared state, so a dry run says which
  will be inserted and which updated. Every value must be a literal; a value
  the file cannot fix belongs in the column's DEFAULT. Rows are matched on the
  table's primary key, and a column the file does not name is a column it says
  nothing about.

  Declaring rows does NOT claim the table's other rows. A row the project does
  not declare is reported and never deleted, `--allow-drops` included: user
  data may reference it.

REPOSITORY LIFECYCLE (Echelon repository lifecycle contract v1)
  These need no database. They manage the one file Strata owns in a consumer
  repository, .echelon/strata.json, which pins the Strata release the
  repository uses. Output is one JSON document on stdout; exit 0 success,
  2 invalid invocation, 3 the desired state is not satisfied.

  version                          Print this executable's release identity
                                   (system id, repository, release version,
                                   source commit).
  init --root <repository>         Pin this release in the repository. Leaves
                                   an equal pin alone; never moves another one.
  upgrade --root <repository>      Move an existing pin to this release. Never
                                   installs, never downgrades.
  verify --root <repository>       Exit 0 only when the repository pins exactly
                                   this release. Read-only.
  status --root <repository>       The same check, as a status report.
  doctor --root <repository>       The same check plus advisories, such as a
                                   development build with no source commit.

  `init` without --root is the project command above.

NOTES
  Every answer carries its analysis scope. A result is bounded by what was
  actually inspected; "no readers" is not the same claim as "nothing reads it".

  Without --corpus, no SQL is indexed, so readers/writers are necessarily
  empty and every answer says so.

  `validate` distinguishes "does not exist" from "could not be verified" and
  never merges them. An incomplete catalog snapshot yields exit 2, not exit 1:
  Strata does not claim absence it cannot support, because an author who
  "fixes" working SQL to satisfy a false error is worse off than with no
  validator at all.

  For a multi-query session: run `strata scope` once, then pass --brief on
  each answer. The scope is identical across queries against one snapshot, so
  repeating it costs more than the answers themselves.
"""

/// Parse `schema.object`. An unqualified name is accepted and stays
/// unqualified — resolution against search_path is the analysis tier's job,
/// not the CLI's (RK-006).
let private parseName (text: string) =
    match text.Split('.') with
    | [| schema; name |] -> QualifiedName.qualified (Identifier.unquoted schema) (Identifier.unquoted name)
    | _ -> QualifiedName.unqualified (Identifier.unquoted text)

let private valueOf (flag: string) (argv: string list) =
    argv
    |> List.pairwise
    |> List.tryPick (fun (a, b) -> if a = flag then Some b else None)

/// A Debug binary is roughly 1.6x slower than a Release one on the extraction
/// path. Two published timings were taken from a Debug build without anyone
/// noticing, because nothing in the invocation or the output said so. Saying
/// it here, on stderr, means a timing cannot be recorded silently again;
/// stderr keeps it out of `--json` output, which stays byte-identical.
let private announceBuildConfiguration () =
#if DEBUG
    eprintfn "strata: DEBUG build - timings from this binary are not representative of Release"
#else
    ()
#endif

/// This executable's release identity, stamped at build time into the
/// informational version as `<Version>+<source commit>`.
let private releaseIdentity () =
    let assembly = Reflection.Assembly.GetExecutingAssembly()

    match Reflection.CustomAttributeExtensions.GetCustomAttribute<Reflection.AssemblyInformationalVersionAttribute> assembly with
    | null -> Lifecycle.releaseOf (string (assembly.GetName().Version))
    | attribute -> Lifecycle.releaseOf attribute.InformationalVersion

/// Aegis for this process. Faults go to standard error; nothing is persisted
/// (aegis-boundaries.json).
let private aegis = Boundary.configure [ Sinks.standardError ]

let private run argv =
    announceBuildConfiguration ()
    let args = List.ofArray argv

    if List.isEmpty args || List.contains "--help" args || List.contains "-h" args then
        printfn "%s" usage
        0
    else

    // The Echelon repository lifecycle contract (Lifecycle.fs) needs no
    // database and no project, so it is dispatched before either is looked for.
    match Lifecycle.tryParse args with
    | Some request -> Lifecycle.execute (releaseIdentity ()) request
    | None ->

    let connection =
        match valueOf "--connection" args with
        | Some c -> Some c
        | None ->
            match Environment.GetEnvironmentVariable "STRATA_PG" with
            | null | "" -> None
            | value -> Some value

    /// The arguments that are not flags, and not a flag's VALUE.
    ///
    /// Filtering on `--` alone is not enough and was wrong: in
    /// `add schema/x.sql --project ./db`, the directory does not start with `--`,
    /// so it survived the filter and `add` tried to add it as an object file.
    /// It went unnoticed because every earlier command reads at most one
    /// positional and the stray value landed after it.
    let positional =
        // The flags that consume the argument after them. Listed rather than
        // guessed, because guessing is the bug above.
        let takesValue =
            set [ "--connection"; "--corpus"; "--project"; "--out"; "--artifact"
                  "--search-path"; "--key"; "--public-key" ]

        let rec collect remaining acc =
            match remaining with
            | [] -> List.rev acc
            | (flag: string) :: rest when takesValue.Contains flag ->
                collect (match rest with _ :: tail -> tail | [] -> []) acc
            | flag :: rest when flag.StartsWith "--" -> collect rest acc
            | value :: rest -> collect rest (value :: acc)

        collect args []

    let projectRoot =
        match valueOf "--project" args with
        | Some dir -> dir
        | None -> "."

    // `keygen`, `sign` and `validate --artifact` touch no database, so they are
    // dispatched BEFORE a connection is required. That is not a convenience: the
    // machine holding a signing key has no business holding deployment
    // credentials, and the places offline validation is worth the most — an
    // editor, a pre-commit hook, a fork's pull request — have neither
    // (`DF-STRATA-2026-2F6B`).
    match positional, valueOf "--artifact" args with
    // The manifest commands need no database either. A manifest is a statement
    // about FILES, and someone adding a table is in a checkout, not in front of
    // a production connection string.
    | "init" :: _, _ ->
        ProjectCommands.init projectRoot (List.contains "--force" args)

    | "add" :: paths, _ when not (List.isEmpty paths) ->
        ProjectCommands.add projectRoot paths

    | "add" :: _, _ ->
        eprintfn "error: add needs at least one path, relative to the project root."
        2

    | "sync" :: _, _ ->
        ProjectCommands.sync projectRoot (List.contains "--confirm" args)

    | "keygen" :: _, _ ->
        match valueOf "--key" args, valueOf "--public-key" args with
        | Some privatePath, Some publicPath ->
            let privatePem, publicPem = Attestation.generateKeyPair ()

            // A missing directory, a read-only volume, a path that is a
            // directory: all ordinary, and all of them used to come out as an
            // unhandled exception and a SIGABRT. A tool that aborts instead of
            // saying what went wrong teaches people to distrust its exit codes.
            let written =
                Boundary.attempt aegis "Strata.Cli.Keygen" "could not write the key pair" 2 (fun () ->
                    IO.File.WriteAllText(privatePath, privatePem)
                    IO.File.WriteAllText(publicPath, publicPem)
                    0)

            if written <> 0 then
                exit written

            // Best effort: on Unix this is the difference between a key only its
            // owner can read and one every process on the box can.
            try
                IO.File.SetUnixFileMode(privatePath, IO.UnixFileMode.UserRead ||| IO.UnixFileMode.UserWrite)
            with _ ->
                eprintfn "warning: could not restrict permissions on %s. Check them yourself." privatePath

            printfn "Wrote a private key to %s and its public key to %s." privatePath publicPath
            printfn ""
            printfn "The private key is the whole of the guarantee. `strata deploy --require-signature`"
            printfn "proves that whoever holds THIS FILE signed the artifact, and nothing more — so an"
            printfn "agent that can read it can forge exactly as well as you can."
            0
        | _ ->
            eprintfn "error: keygen needs --key <private.pem> and --public-key <public.pem>."
            2

    | "sign" :: _, Some artifactPath ->
        match valueOf "--key" args with
        | None ->
            eprintfn "error: sign needs --key <private.pem>. Make one with `strata keygen`."
            2
        | Some keyPath when not (IO.File.Exists artifactPath) ->
            ignore keyPath
            eprintfn "error: no artifact at %s." artifactPath
            2
        | Some keyPath when not (IO.File.Exists keyPath) ->
            eprintfn "error: no key at %s. Make one with `strata keygen`." keyPath
            2
        | Some keyPath ->
            match Attestation.readFile (IO.File.ReadAllText artifactPath) with
            | Error message ->
                eprintfn "error: %s" message
                2
            | Ok (resolved, wrapper) ->
                match Attestation.sign (IO.File.ReadAllText keyPath) resolved with
                | Error message ->
                    eprintfn "error: %s" message
                    2
                | Ok signature ->
                    Boundary.attempt aegis "Strata.Cli.Sign" "could not write the signed artifact" 2 (fun () ->
                        IO.File.WriteAllText(
                            artifactPath,
                            Attestation.renderFile
                                { wrapper with
                                    Digest = Some(Attestation.digestOf resolved)
                                    Signature = Some(Attestation.SignatureAlgorithm, signature) }
                                resolved)

                        printfn "Signed %s." artifactPath
                        0)

    | "sign" :: _, None ->
        eprintfn "error: sign needs --artifact <file>."
        2

    | "validate" :: sqlPath :: _, Some artifactPath ->
        let parser = PgParserAdapter.PostgresParser() :> Strata.Analysis.DialectPort.IDialectParser

        Boundary.attempt aegis "Strata.Cli.ValidateOffline" "could not validate the SQL against the artifact" 2 (fun () ->
            OfflineValidation.run
                parser
                artifactPath
                sqlPath
                (valueOf "--search-path" args)
                (List.contains "--json" args))

    | "validate" :: _, Some _ ->
        eprintfn "error: validate needs a path to a .sql file."
        2

    | _ ->

    match connection with
    | None ->
        eprintfn "error: no connection string. Pass --connection or set STRATA_PG."
        2
    | Some connectionString ->

    // An unreadable connection string is the operator's input, refused here
    // as such. Left to the adapters it is an ArgumentException, which the
    // Aegis boundary rightly treats as a defect and re-raises.
    match ConnectionString.validate connectionString with
    | Error message ->
        eprintfn "error: %s" message
        2
    | Ok () ->


    // `check` is not a retrieval query — it reads a file and returns an exit
    // code — so it is dispatched before the query parser.
    let corpusDirectory =
        match valueOf "--corpus" args with
        | Some dir -> Some dir
        | None ->
            match Environment.GetEnvironmentVariable "STRATA_CORPUS" with
            | null | "" -> None
            | value -> Some value

    let gateFile =
        match positional with
        | "check" :: path :: _ -> Some path
        | _ -> None

    let validateFile =
        match positional with
        | "validate" :: path :: _ -> Some path
        | _ -> None

    let wantsPlan =
        match positional with
        | "plan" :: _
        | "apply" :: _ -> true
        | _ -> false

    /// `compile` reads the project and asks a server what the DECLARED side
    /// means. It never looks at the target's schema — that is the half of a
    /// deployment that cannot be compiled (`DF-STRATA-2026-2F6B`) — so the
    /// connection it takes may be any PostgreSQL of the right version.
    let wantsCompile =
        match positional with
        | "compile" :: _ -> true
        | _ -> false

    /// `deploy` reads an artifact and a target, and never the project. That is
    /// the guarantee: the same bytes go to staging and to production, so "what
    /// we tested is what we shipped" is a fact about the input rather than a
    /// claim about a process.
    let wantsDeploy =
        match positional with
        | "deploy" :: _ -> true
        | _ -> false

    /// `drift` asks whether a server still matches an artifact. Read-only, and
    /// it needs no deploy credentials — it runs from a monitoring host.
    let wantsDrift =
        match positional with
        | "drift" :: _ -> true
        | _ -> false


    let wantsApply =
        match positional with
        | "apply" :: _ -> true
        | _ -> false

    let query =
        match positional with
        | "scope" :: _ -> Ok Retrieval.ScopeOnly
        | "inspect" :: name :: _ -> Ok(Retrieval.Inspect(parseName name))
        | "relationships" :: name :: _ -> Ok(Retrieval.Relationships(parseName name))
        | "path" :: a :: b :: _ -> Ok(Retrieval.Path(parseName a, parseName b))
        | "impact" :: target :: _ ->
            // schema.table.column — the last segment is the column.
            match target.Split('.') with
            | [| schema; table; column |] ->
                Ok(
                    Retrieval.ColumnImpact(
                        QualifiedName.qualified (Identifier.unquoted schema) (Identifier.unquoted table),
                        Identifier.unquoted column
                    )
                )
            | _ -> Error "impact needs a fully qualified schema.table.column"
        | "readers" :: name :: _ -> Ok(Retrieval.Readers(parseName name))
        | "writers" :: name :: _ -> Ok(Retrieval.Writers(parseName name))
        | "validate" :: _ -> Error "validate needs a path to a .sql file"
        | "plan" :: _ -> Error "plan takes no positional arguments; use --project"
        | "apply" :: _ -> Error "apply takes no positional arguments; use --project"
        | "compile" :: _ -> Error "compile takes no positional arguments; use --project and --out"
        | "init" :: _ -> Error "init takes no positional arguments; use --project"
        | "sync" :: _ -> Error "sync takes no positional arguments; use --project"
        | "deploy" :: _ -> Error "deploy takes no positional arguments; use --artifact"
        | "drift" :: _ -> Error "drift takes no positional arguments; use --artifact"
        | "keygen" :: _ -> Error "keygen takes no positional arguments; use --key and --public-key"
        | "sign" :: _ -> Error "sign takes no positional arguments; use --artifact and --key"
        | command :: _ -> Error(sprintf "unknown or incomplete command: %s" command)
        | [] -> Error "no command given"

    let deploymentOptions corpusRoots : Deployment.Options =
        { AllowDrops = List.contains "--allow-drops" args
          Apply = List.contains "--confirm" args || wantsApply
          Confirm = List.contains "--confirm" args
          Approve = List.contains "--approve" args
          Json = List.contains "--json" args
          Brief = List.contains "--brief" args
          CorpusRoots = corpusRoots
          DriftOnly = false }

    if wantsDrift then
        match valueOf "--artifact" args with
        | None ->
            eprintfn "error: drift needs --artifact <file>, produced by `strata compile`."
            2
        | Some artifactPath ->
            let parser = PgParserAdapter.PostgresParser() :> Strata.Analysis.DialectPort.IDialectParser

            Boundary.attempt aegis "Strata.Cli.Drift" "could not check the server for drift" 2 (fun () ->
                Deploy.drift
                    parser
                    connectionString
                    artifactPath
                    (match corpusDirectory with Some dir -> [ dir ] | None -> [])
                    (List.contains "--json" args))

    elif wantsDeploy then
        match valueOf "--artifact" args with
        | None ->
            eprintfn "error: deploy needs --artifact <file>, produced by `strata compile`."
            2
        | Some artifactPath ->
            let parser = PgParserAdapter.PostgresParser() :> Strata.Analysis.DialectPort.IDialectParser

            // No manifest to fall back on: an artifact records the project, and
            // the corpus is the one thing it deliberately does not carry —
            // where the application SQL lives is a property of the deploying
            // environment, not of the compiled schema.
            let corpusRoots =
                match corpusDirectory with
                | Some dir -> [ dir ]
                | None -> []

            // The warning for an empty corpus is `Deployment.run`'s, not this
            // branch's — saying it twice teaches people to skim it.
            Boundary.attempt aegis "Strata.Cli.Deploy" "could not complete the deployment" 2 (fun () ->
                Deploy.run
                    parser
                    connectionString
                    artifactPath
                    (List.contains "--require-signature" args)
                    (valueOf "--public-key" args |> Option.map IO.File.ReadAllText)
                    { deploymentOptions corpusRoots with Apply = true })

    elif wantsCompile then
        match valueOf "--out" args with
        | None ->
            eprintfn "error: compile needs --out <file>, the artifact to write."
            2
        | Some outputPath ->
            let parser = PgParserAdapter.PostgresParser() :> Strata.Analysis.DialectPort.IDialectParser
            Compile.run parser connectionString projectRoot outputPath

    elif wantsPlan then
        Boundary.attempt aegis "Strata.Cli.Plan" "could not plan the deployment" 2 (fun () ->
            let parser = PgParserAdapter.PostgresParser() :> Strata.Analysis.DialectPort.IDialectParser

            match Compile.load parser projectRoot with
            | Error message ->
                eprintfn "error: %s" message
                2
            | Ok loaded ->
                let project = loaded.Project
                let declared = loaded.Declared

                // A file that could not even be located or read never reached
                // the loader, so its failure has to be folded in here or the
                // desired state would call itself complete while missing it.
                // `compile` refuses instead; the two share the reading so they
                // cannot disagree about what the project SAYS.
                let desired = Compile.snapshot loaded

                for path, reason in loaded.Problems do
                    eprintfn "warning: %s: %s" path reason

                // `plan` reports what `compile` refuses, for the same reason it
                // reports an unreadable file rather than stopping: a human is
                // reading this and can decide. The artifact is where a rule the
                // project declared has to be true.
                for violation in loaded.Violations do
                    eprintfn
                        "warning: %s: %s [%s]"
                        (QualifiedName.display violation.Object)
                        violation.Detail
                        violation.Rule

                // `apply` is a deployment with no artifact between the project
                // and the database, so the rule has to be true here or nowhere.
                // A rule asked for wrongly is a rule that is not on, so it
                // refuses too. The warnings above say what is wrong with each.
                if wantsApply && not (List.isEmpty loaded.Misasked) then
                    eprintfn
                        "error: strata.json asks for its rules wrongly in %d place(s). Nothing was applied."
                        (List.length loaded.Misasked)

                    1
                elif wantsApply && not (List.isEmpty loaded.Violations) then
                    eprintfn
                        "error: the project breaks %d invariant(s) it declares. Nothing was applied."
                        (List.length loaded.Violations)

                    1
                else

                // Where the application SQL lives is the one thing the
                // directory tree cannot say, so it comes from --corpus or
                // from the manifest.
                let corpusRoots =
                    match corpusDirectory with
                    | Some dir -> [ dir ]
                    | None ->
                        project.Manifest.CorpusRoots
                        |> List.map (fun root -> IO.Path.Combine(projectRoot, root))

                // Everything about the declared side that only a server can
                // settle: view text, defaults, check and policy expressions,
                // and reference rows through the real column types. `deploy`
                // is handed the same value, read from an artifact something
                // else resolved earlier (`DF-STRATA-2026-2F6B`).
                let resolved = Resolution.resolve connectionString declared

                for warning in resolved.Warnings do
                    eprintfn "warning: %s" warning

                Deployment.run
                    parser
                    connectionString
                    { deploymentOptions corpusRoots with Apply = wantsApply }
                    project.Schemas
                    desired
                    resolved)
    else

    match validateFile with
    | Some path when not (IO.File.Exists path) ->
        eprintfn "error: file not found: %s" path
        2
    | Some path ->
        Boundary.attempt aegis "Strata.Cli.Validate" "could not validate the SQL file against the server" 2 (fun () ->
            let snapshot = CatalogIntrospection.introspect connectionString

            let searchPath =
                match CatalogIntrospection.readSearchPath connectionString with
                | Ok p -> p
                | Error _ -> []

            let parser = PgParserAdapter.PostgresParser() :> Strata.Analysis.DialectPort.IDialectParser
            let text = IO.File.ReadAllText path
            let report = Validation.validate parser snapshot searchPath text

            if List.contains "--json" args then
                printfn "%s" (Validation.toJson path report)
            else
                printfn "%s" (Validation.toText path report)

            let referenceCode = Validation.Report.exitCode report

            // Tier 3. Opt-in, and the reason is in `TypeChecking`: running it
            // automatically would turn every DDL file from a clean exit 0 into
            // "unverifiable", and `unverifiable` only works as a signal while it
            // is rare.
            if List.contains "--types" args then
                match TypeCheck.check connectionString (TypeChecking.statements parser text) with
                | Microsoft.FSharp.Core.Error message ->
                    eprintfn ""
                    eprintfn "warning: types could not be checked (%s)." message
                    eprintfn "         References were still checked; types were not." 
                    max referenceCode 2
                | Ok result ->
                    // The stronger claim wins, so a file whose references are
                    // fine and whose types are wrong is WRONG.
                    max referenceCode (TypeChecking.report result)
            else
                // The record warns the two tiers must not disagree SILENTLY.
                // They cannot disagree here — one of them did not run — so the
                // gap is named instead.
                if not (List.contains "--json" args) then
                    printfn ""
                    printfn "Types were NOT checked. Re-run with --types to have the server plan each"
                    printfn "statement, which catches type mismatches, bad function signatures and"
                    printfn "ambiguous columns that a reference check cannot see."

                referenceCode)

    | None ->

    match gateFile with
    | Some path when not (IO.File.Exists path) ->
        eprintfn "error: proposed migration not found: %s" path
        2
    | Some path ->
        Boundary.attempt aegis "Strata.Cli.Check" "could not check the proposed migration" 2 (fun () ->
            let snapshot = CatalogIntrospection.introspect connectionString

            let searchPath =
                match CatalogIntrospection.readSearchPath connectionString with
                | Ok p -> p
                | Error _ -> []

            let parser = PgParserAdapter.PostgresParser() :> Strata.Analysis.DialectPort.IDialectParser

            // The gate needs the corpus: without it there are no dependencies,
            // and the scope will correctly refuse to support an absence claim.
            let corpusSources =
                match corpusDirectory with
                | None -> []
                | Some directory ->
                    match FileCorpus.read directory with
                    | Ok r -> r.Sources
                    | Error _ -> []

            let analysis = CorpusPipeline.analyse parser snapshot searchPath corpusSources
            let graph = CorpusPipeline.buildGraph snapshot analysis
            let scope = CorpusPipeline.toScope parser snapshot analysis

            let proposedText = IO.File.ReadAllText path

            let changes =
                parser.ParseScript proposedText
                |> List.collect (fun parsed ->
                    match parsed with
                    | Strata.Analysis.DialectPort.Failed (_, error) ->
                        // A migration statement that does not parse is not a
                        // migration statement with no effect.
                        [ Strata.Analysis.ProposedChange.UnclassifiedChange(sprintf "unparseable: %s" error.Message) ]
                    | Strata.Analysis.DialectPort.Parsed (location, extraction) ->
                        let statementText =
                            if location.Length > 0 && location.Offset + location.Length <= proposedText.Length then
                                proposedText.Substring(location.Offset, location.Length)
                            else
                                proposedText

                        Strata.Analysis.ProposedChange.ofStatement extraction
                        |> List.map (Strata.Analysis.ProposedChange.refineWithText statementText))

            let result = DeploymentGate.run graph scope changes

            if List.contains "--json" args then
                printfn "%s" (DeploymentGate.toJson result)
            else
                printfn "%s" (DeploymentGate.toText result)

            DeploymentGate.Verdict.exitCode result.Verdict)

    | None ->

    match query with
    | Error message ->
        eprintfn "error: %s" message
        eprintfn ""
        eprintfn "%s" usage
        2
    | Ok query ->

    // A host failure is reported as a failure, never as an empty result.
    Boundary.attempt aegis "Strata.Cli.Query" "could not answer the query" 1 (fun () ->
        let snapshot = CatalogIntrospection.introspect connectionString

        let searchPath =
            match CatalogIntrospection.readSearchPath connectionString with
            | Ok path -> path
            | Error _ ->
                // An unreadable search_path is not an empty one. Leaving it
                // empty keeps unqualified names PartiallyResolved rather than
                // resolving them against a guess (RK-006).
                []

        let graph, scope, readFailures =
            match corpusDirectory with
            | None ->
                // No corpus indexed: declared relationships only, and no
                // read/write dependencies. The scope says so rather than
                // leaving the emptiness to be misread (§144.11).
                { SemanticGraph.empty with
                    Relationships = SemanticGraph.declaredFrom snapshot
                    Dependencies = [] },
                { Scope.nothingAnalyzed with
                    LiveDatabaseInspected = true
                    SchemaCompleteness = snapshot.Completeness
                    Corpus = CorpusScope.empty
                    // No SQL was parsed, so grammar compatibility does not
                    // arise. That is a different statement from "the grammars
                    // match", and the type keeps them apart.
                    DialectCompatibility = NoParsingPerformed },
                []

            | Some directory ->
                match FileCorpus.read directory with
                | Error message ->
                    eprintfn "error: %s" message
                    exit 1
                | Ok corpusRead ->
                    let parser = PgParserAdapter.PostgresParser() :> Strata.Analysis.DialectPort.IDialectParser

                    let analysis =
                        CorpusPipeline.analyse parser snapshot searchPath corpusRead.Sources

                    CorpusPipeline.buildGraph snapshot analysis,
                    CorpusPipeline.toScope parser snapshot analysis,
                    corpusRead.Failures

        let answer = Retrieval.answer snapshot graph scope query

        // Files Strata could not read are reported before the answer, because
        // they bound it and a reader must not miss them.
        for failure in readFailures do
            eprintfn "warning: could not read %s: %s" failure.Path failure.Reason

        if List.contains "--json" args then
            if List.contains "--brief" args then
                printfn "%s" (Retrieval.toJsonBrief answer)
            else
                printfn "%s" (Retrieval.toJson answer)
        else
            printfn "%s" (Retrieval.toText answer)

        0)

[<EntryPoint>]
let main argv =
    Boundary.attempt aegis "Strata.Cli" "could not complete the requested operation" 1 (fun () -> run argv)
