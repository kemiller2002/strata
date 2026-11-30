namespace Strata.Application.SchemaDiff

open Strata.Semantic.Identity
open Strata.Semantic.Schema

/// The whole rebuild of a materialized view, including what the DROP takes
/// with it (WI-0120).
///
/// Dropping a materialized view discards its indexes and the comments on it,
/// on its columns and on those indexes. The catalog still holds them when the
/// plan is built, so the diff sees nothing missing and proposes nothing; the
/// rebuild itself therefore has to put back what the project declares, after
/// the REFRESH, in the same statement list and so the same transaction.
module MaterializedViewRebuild =

    let private statementText (text: string) = text.Trim().TrimEnd(';')

    /// Drop, create, refresh, then each declared index and each declared
    /// comment. None when `MaterializedViewSql.replace` has no statement.
    ///
    /// Indexes come first because a comment on an index needs the index. A
    /// view with neither declared yields exactly what `replace` yields.
    let statement
        (indexDeclarations: ((QualifiedName * Identifier) * string) list)
        (comments: Comment list)
        (name: QualifiedName)
        (text: string)
        : string option =
        MaterializedViewSql.replace name text
        |> Option.map (fun rebuilt ->
            let indexes = indexDeclarations |> List.filter (fun ((table, _), _) -> Names.same table name)

            let indexNames =
                indexes |> List.map (fun ((_, index), _) -> QualifiedName.display { name with Name = index })

            let ownComment (c: Comment) =
                match c.Target with
                | CommentTarget.Relation (_, target) ->
                    Names.same target name || List.contains (QualifiedName.display target) indexNames
                | CommentTarget.Column (relation, _) -> Names.same relation name
                | _ -> false

            [ rebuilt ]
            @ (indexes |> List.map (snd >> statementText))
            @ (comments |> List.filter ownComment |> List.map (fun c -> CommentSql.set c.Target c.Text))
            |> String.concat ";\n")
