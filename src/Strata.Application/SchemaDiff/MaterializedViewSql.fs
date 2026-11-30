namespace Strata.Application.SchemaDiff

open Strata.Semantic.Identity

/// SQL that rebuilds a materialized view (WI-0101).
///
/// PostgreSQL has no `CREATE OR REPLACE MATERIALIZED VIEW`, so converging one
/// is a drop, a create and a refresh, which discards the stored result and
/// takes an ACCESS EXCLUSIVE lock. The gate blocks the change for that reason.
module MaterializedViewSql =

    open PostgresSql

    /// Whether a declaration asks for an unpopulated view.
    let private declaredWithNoData (text: string) =
        System.Text.RegularExpressions.Regex.IsMatch(
            text.TrimEnd().TrimEnd(';'),
            @"\bWITH\s+NO\s+DATA\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
        )

    /// Drop, create from the declared text, refresh, as one statement list.
    ///
    /// The refresh is skipped when the declaration says `WITH NO DATA`, so a
    /// view declared unpopulated is not populated by the rebuild. A text that
    /// is not `CREATE MATERIALIZED VIEW` yields None and stops the apply.
    /// There is no CASCADE: a dependent view makes the DROP fail, and the plan
    /// being one transaction, it rolls back whole rather than dropping it.
    let replace (name: QualifiedName) (text: string) : string option =
        match RedefinitionSql.words text 0 |> Seq.truncate 3 |> List.ofSeq with
        | [ ("CREATE", _); ("MATERIALIZED", _); ("VIEW", _) ] ->
            let target = quoteName name
            let rebuilt = sprintf "DROP MATERIALIZED VIEW %s;\n%s" target (text.Trim().TrimEnd(';'))

            Some(
                if declaredWithNoData text then rebuilt
                else sprintf "%s;\nREFRESH MATERIALIZED VIEW %s" rebuilt target
            )
        | _ -> None
