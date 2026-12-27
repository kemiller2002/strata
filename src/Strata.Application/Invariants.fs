namespace Strata.Application

open Strata.Semantic.Identity
open Strata.Semantic.Schema

/// Rules a project declares about itself.
///
/// Authority for: compile-time checks about the PROJECT's rules, as opposed to
/// PostgreSQL's.
///
/// ## Why these belong with the type check rather than in a linter
///
/// `DF-STRATA-2026-8B60` puts three questions in one pass: does it parse, do the
/// names exist, do the types work. "Every table has a primary key" is the same
/// KIND of question — decidable from the project alone, answerable before
/// anything is deployed, and worth stopping a build over. The difference is only
/// whose rule it is.
///
/// Separating them would mean a project could compile and still be wrong in a
/// way its own authors had written down, which is the definition of a check
/// nobody runs.
///
/// ## An invariant nobody asked for is not enforced
///
/// Every rule here is opt-in, by name, in `strata.json`. Turning them all on by
/// default would fail every existing project on upgrade, and a check everyone
/// disables protects nobody — the same reasoning that keeps `--require-signature`
/// and `--types` opt-in.
///
/// ## An invariant NAME nobody recognises is an error
///
/// A misspelled rule in a manifest must not read as "no rule". A project that
/// asks for `everyTableHasAPrimarykey` and gets silence has a security or
/// correctness control it believes is on and is not, which is strictly worse
/// than never having asked. Unknown names are refused and the known ones listed.
module Invariants =

    /// One rule a project can ask for.
    type Rule =
        { /// The name as it appears in `strata.json`.
          Name: string
          /// What it rules out, in one line, for the error message and the help.
          Summary: string }

    /// A rule a project asked for and broke.
    type Violation =
        { Rule: string
          /// The object at fault, so the message points somewhere.
          Object: QualifiedName
          Detail: string }

    let everyTableHasAPrimaryKey =
        { Name = "everyTableHasAPrimaryKey"
          Summary = "a table with no primary key has no identity, so nothing can reference or de-duplicate its rows" }

    let noGrantsToPublic =
        { Name = "noGrantsToPublic"
          Summary = "PUBLIC includes every current and future role, so a grant to it cannot be reasoned about" }

    let everyForeignKeyIsIndexed =
        { Name = "everyForeignKeyIsIndexed"
          Summary =
            "an unindexed foreign key makes every delete on the parent scan the child, and takes a lock while it does" }

    let applicationRolesHoldNoTablePrivileges =
        { Name = "applicationRolesHoldNoTablePrivileges"
          Summary =
            "an application role with a privilege on a table, or a write on a view of one, reads or changes it past every routine written to guard it" }

    /// Every rule this build knows. Named individually rather than discovered by
    /// reflection: a rule that appears because someone added a type is a rule
    /// nobody decided to ship.
    let all = [ everyTableHasAPrimaryKey; noGrantsToPublic; everyForeignKeyIsIndexed; applicationRolesHoldNoTablePrivileges ]

    let private tables (snapshot: SchemaSnapshot) =
        snapshot.Objects
        |> List.choose (fun o ->
            match o with
            | TableObject t -> Some t
            | _ -> None)

    let private folded (names: Identifier list) = names |> List.map Identifier.folded

    /// Names a project asked for that this build does not know.
    let unknown (requested: string list) =
        let known = all |> List.map (fun r -> r.Name) |> Set.ofList
        requested |> List.filter (fun name -> not (known.Contains name))

    let private checkPrimaryKeys (snapshot: SchemaSnapshot) =
        tables snapshot
        |> List.filter (fun t -> t.PrimaryKey.IsNone)
        |> List.map (fun t ->
            { Rule = everyTableHasAPrimaryKey.Name
              Object = t.Name
              Detail = "declares no primary key" })

    let private checkPublicGrants (grants: Grant list) =
        grants
        |> List.filter (fun g -> g.Grantee.ToUpperInvariant() = "PUBLIC")
        |> List.map (fun g ->
            { Rule = noGrantsToPublic.Name
              Object =
                match GrantTarget.schema g.Target with
                | Some schema -> QualifiedName.qualified schema (Identifier.unquoted "(grant)")
                | None -> QualifiedName.unqualified (Identifier.unquoted "(grant)")
              Detail = sprintf "grants %s to PUBLIC" (String.concat ", " g.Privileges) })

    /// A foreign key is indexed when some declared index or key begins with its
    /// columns, in order.
    ///
    /// A PREFIX, not an exact match: an index on `(a, b)` serves a foreign key on
    /// `(a)`, and PostgreSQL will use it. Requiring exactness would report a
    /// project that is already correct, and a rule that cries wolf is a rule that
    /// gets switched off.
    ///
    /// The primary key and unique constraints count, because both are backed by
    /// an index.
    let private checkForeignKeyIndexes (snapshot: SchemaSnapshot) =
        tables snapshot
        |> List.collect (fun t ->
            let covering =
                [ yield! t.Indexes |> List.map (fun i -> folded i.Columns)
                  match t.PrimaryKey with
                  | Some pk -> yield folded pk.Columns
                  | None -> ()
                  yield! t.UniqueConstraints |> List.map (fun u -> folded u.Columns) ]

            t.ForeignKeys
            |> List.filter (fun fk ->
                let wanted = folded fk.Columns

                not (
                    covering
                    |> List.exists (fun columns ->
                        List.length columns >= List.length wanted
                        && List.truncate (List.length wanted) columns = wanted)
                ))
            |> List.map (fun fk ->
                { Rule = everyForeignKeyIsIndexed.Name
                  Object = t.Name
                  Detail =
                    sprintf
                      "the foreign key on (%s) has no index beginning with those columns"
                      (fk.Columns |> List.map (fun c -> c.Text) |> String.concat ", ") }))

    /// A declared grant on a table, or on a column of one, to a role the
    /// project names in `applicationRoles`.
    ///
    /// ANY privilege, not only SELECT, INSERT, UPDATE and DELETE: TRUNCATE
    /// empties the table and TRIGGER attaches code to it, and a rule that
    /// listed the bad ones would be wrong the day PostgreSQL added one.
    ///
    /// PUBLIC counts, because every application role is a member of it.
    ///
    /// SELECT on a view is not at fault: a view is a deliberate interface to
    /// read through. Any other privilege on one is, because PostgreSQL carries a
    /// write on a simple view out on the table beneath it, with the view
    /// owner's privileges. The model does not say which views are simple, and
    /// the rule does not need it: a write on any other view fails unless an
    /// INSTEAD OF trigger or a rule takes it, and a project cannot declare
    /// either on a view, so the grant is a way past the routines or it is
    /// useless. A trigger or rule made outside the project is out of sight, and
    /// the grant is refused there too. A materialized view takes no writes at
    /// all.
    ///
    /// A relation the project does not declare is at fault, because Strata
    /// cannot say what it is and the quiet direction is the wrong one.
    ///
    /// What this cannot see is a privilege that is not a declared grant: a role
    /// that owns the table, one inherited through membership of another role, or
    /// one granted outside the project.
    let private checkApplicationRoles (applicationRoles: string list) (snapshot: SchemaSnapshot) (grants: Grant list) =
        let fold (role: string) = role.ToUpperInvariant()
        let covered = "PUBLIC" :: (applicationRoles |> List.map fold) |> Set.ofList

        let named (choose: SchemaObject -> QualifiedName option) =
            snapshot.Objects |> List.choose choose |> List.map QualifiedName.display |> Set.ofList

        let views =
            named (function
                | ViewObject v when not v.IsMaterialized -> Some v.Name
                | _ -> None)

        let harmless =
            named (function
                | ViewObject v when v.IsMaterialized -> Some v.Name
                | SequenceObject s -> Some s.Name
                | _ -> None)

        /// The privileges at fault, and what they are on when it is not a table.
        let faults (name: QualifiedName) (privileges: string list) =
            let shown = QualifiedName.display name

            if harmless.Contains shown then [], ""
            elif views.Contains shown then privileges |> List.filter (fun p -> p <> "SELECT"), " on a view"
            else privileges, ""

        grants
        |> List.filter (fun g -> covered.Contains(fold g.Grantee))
        |> List.choose (fun g ->
            match g.Target with
            | GrantTarget.Relation name
            | GrantTarget.RelationColumn (name, _) ->
                match faults name g.Privileges with
                | [], _ -> None
                | privileges, where ->
                    Some
                        { Rule = applicationRolesHoldNoTablePrivileges.Name
                          Object = name
                          Detail =
                            sprintf
                                "grants %s%s%s to %s"
                                (String.concat ", " privileges)
                                (match g.Target with
                                 | GrantTarget.RelationColumn (_, column) -> sprintf " on column %s" column.Text
                                 | _ -> "")
                                where
                                g.Grantee }
            | _ -> None)

    /// What is wrong with how a project asked for its rules, as opposed to what
    /// the rules found.
    ///
    /// `applicationRolesHoldNoTablePrivileges` says nothing until the project
    /// names its application roles, and nothing about a role whose name is
    /// misspelled. Both are the case `unknown` exists for: a control someone
    /// believes is on and is not. An application role that can do its work
    /// holds SOME declared grant, so one no grant mentions is a misspelling
    /// until shown otherwise.
    let misconfigured (requested: string list) (applicationRoles: string list) (grants: Grant list) : string list =
        let rule = applicationRolesHoldNoTablePrivileges.Name
        let grantees = grants |> List.map (fun g -> g.Grantee.ToUpperInvariant()) |> Set.ofList

        match requested |> List.contains rule, applicationRoles with
        | false, [] -> []
        | false, _ -> [ sprintf "names \"applicationRoles\" but does not declare the invariant that reads them: '%s'" rule ]
        | true, [] -> [ sprintf "declares '%s' but names no \"applicationRoles\", so it would check nothing" rule ]
        | true, roles ->
            roles
            |> List.filter (fun role -> not (grantees.Contains(role.ToUpperInvariant())))
            |> List.map (sprintf "names the application role '%s', which no grant in the project mentions")

    /// Check the rules a project asked for.
    ///
    /// Only the rules NAMED are checked. The result is every violation, not the
    /// first: a build that reports one problem per run makes the author run it
    /// once per problem.
    let check (requested: string list) (applicationRoles: string list) (snapshot: SchemaSnapshot) (grants: Grant list) : Violation list =
        let asked name = requested |> List.contains name

        [ if asked everyTableHasAPrimaryKey.Name then yield! checkPrimaryKeys snapshot
          if asked noGrantsToPublic.Name then yield! checkPublicGrants grants
          if asked everyForeignKeyIsIndexed.Name then yield! checkForeignKeyIndexes snapshot
          if asked applicationRolesHoldNoTablePrivileges.Name then
              yield! checkApplicationRoles applicationRoles snapshot grants ]
        |> List.sortBy (fun v -> QualifiedName.display v.Object, v.Rule, v.Detail)
