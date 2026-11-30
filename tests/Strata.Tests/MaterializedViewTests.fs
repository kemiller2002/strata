module Strata.Tests.MaterializedViewTests

open Xunit
open Strata.Semantic.Identity
open Strata.Semantic.Schema
open Strata.Semantic.AnalysisScope
open Strata.Analysis.DialectPort
open Strata.Analysis.Graph
open Strata.Analysis.ProposedChange
open Strata.Application
open Strata.Application.SchemaDiff
open Strata.Application.DeploymentGate
open Strata.Host.Postgres

/// WI-0101. A materialized view's definition used to be compared by PRESENCE
/// only, so a changed body read as converged. It now goes through the same
/// shadow normalisation as a plain view; since there is no CREATE OR REPLACE
/// MATERIALIZED VIEW, a difference plans a drop, create and refresh, which the
/// gate blocks by default because it discards the stored result.

let private id' = Identifier.unquoted
let private qn schema name = QualifiedName.qualified (id' schema) (id' name)
let private managed = [ "sales" ]

let private viewLike isMaterialized name definition =
    ViewObject
        { Name = qn "sales" name
          Columns = []
          IsMaterialized = isMaterialized
          Definition = definition
          Scope = Managed }

let private matview = viewLike true
let private plainView = viewLike false

let private snapshot objects =
    { Objects = objects
      ServerVersion = None
      Completeness = Completeness.ofList [ "relations", Complete ] }

let private plan normalised desired actual =
    Plan.run
        { Inputs.between (snapshot desired) (snapshot actual) with
            AllowDrops = true
            ManagedSchemas = managed
            ExistingSchemas = Some managed
            NormalisedViews = normalised }

let private declaredNormalised = " SELECT id FROM sales.orders WHERE total > 0;"
let private deployed = " SELECT id FROM sales.orders;"

[<Fact>]
let ``a materialized view whose normalised definition differs is replaced`` () =
    let result =
        plan [ "sales.m", declaredNormalised ] [ matview "m" "" ] [ matview "m" deployed ]

    Assert.Contains(result.Changes, fun c -> c = ReplaceMaterializedView(qn "sales" "m"))
    Assert.DoesNotContain(result.Changes, fun c -> c = ReplaceView(qn "sales" "m"))

[<Fact>]
let ``a materialized view whose normalised definition matches produces no plan and no disclosure`` () =
    let result = plan [ "sales.m", deployed ] [ matview "m" "" ] [ matview "m" deployed ]

    Assert.Empty result.Changes
    Assert.DoesNotContain(result.Suppressed, fun s -> s.Reason = NotCompared)

[<Fact>]
let ``leading and trailing whitespace around a matching definition produces no plan`` () =
    // The comparison trims exactly as it does for a plain view. Formatting
    // inside the body is normalised by the server on the declared side.
    let result =
        plan [ "sales.m", "\n   SELECT id FROM sales.orders;  \n" ] [ matview "m" "" ] [ matview "m" deployed ]

    Assert.Empty result.Changes

[<Fact>]
let ``a materialized view that could not be normalised is disclosed, never assumed equal`` () =
    let result = plan [] [ matview "m" "" ] [ matview "m" deployed ]

    Assert.Empty result.Changes
    Assert.Contains(result.Suppressed, fun s ->
        s.Reason = NotCompared && s.Detail.Contains "materialized view" && s.Detail.Contains "NOT compared")

[<Fact>]
let ``a plain view and a materialized view are replaced by their own change kinds`` () =
    let result =
        plan
            [ "sales.m", declaredNormalised; "sales.v", declaredNormalised ]
            [ matview "m" ""; plainView "v" "" ]
            [ matview "m" deployed; plainView "v" deployed ]

    Assert.Contains(result.Changes, fun c -> c = ReplaceMaterializedView(qn "sales" "m"))
    Assert.Contains(result.Changes, fun c -> c = ReplaceView(qn "sales" "v"))

[<Fact>]
let ``a materialized view created in a plan is still just created`` () =
    let result = plan [] [ matview "m" "" ] []

    Assert.Contains(result.Changes, fun c -> c = CreateView(qn "sales" "m"))
    Assert.DoesNotContain(result.Changes, fun c -> c = ReplaceMaterializedView(qn "sales" "m"))

[<Fact>]
let ``replacing a materialized view is destructive`` () =
    Assert.True(Change.isPotentiallyDestructive (ReplaceMaterializedView(qn "sales" "m")))

[<Fact>]
let ``the gate blocks a materialized view replacement even on a clean scan`` () =
    let scope =
        { Scope.nothingAnalyzed with
            LiveDatabaseInspected = true
            SchemaCompleteness = Completeness.ofList [ "relations", Complete ]
            Corpus = { CorpusScope.empty with IndexedSources = [ "file:r.sql" ] } }

    let result = DeploymentGate.run SemanticGraph.empty scope [ ReplaceMaterializedView(qn "sales" "m") ]

    Assert.Equal(Block, result.Verdict)
    Assert.Contains("discards the stored result", (List.head result.Findings).Rationale)

// ---- statement text --------------------------------------------------------

let private statement text =
    MaterializedViewSql.replace (qn "sales" "m") text

[<Fact>]
let ``the replacement drops, creates from the declared text, then refreshes`` () =
    Assert.Equal(
        Some "DROP MATERIALIZED VIEW \"sales\".\"m\";\nCREATE MATERIALIZED VIEW sales.m AS SELECT 1;\nREFRESH MATERIALIZED VIEW \"sales\".\"m\"",
        statement "CREATE MATERIALIZED VIEW sales.m AS SELECT 1;")

[<Fact>]
let ``a view declared WITH NO DATA is not refreshed by the rebuild`` () =
    let sql = statement "CREATE MATERIALIZED VIEW sales.m AS SELECT 1 WITH NO DATA;"

    Assert.True(sql.IsSome)
    Assert.DoesNotContain("REFRESH", sql.Value)

[<Fact>]
let ``a declaration that is not a materialized view yields no statement`` () =
    Assert.Equal(None, statement "CREATE VIEW sales.m AS SELECT 1;")

[<Fact>]
let ``a comment before the declaration does not hide its kind`` () =
    Assert.True((statement "-- docs\nCREATE MATERIALIZED VIEW sales.m AS SELECT 1").IsSome)

// ---- indexes and comments survive the rebuild (WI-0120) --------------------

let private m = qn "sales" "m"
let private declaredText = "CREATE MATERIALIZED VIEW sales.m AS SELECT 1 AS a, 2 AS b;"
let private idxA = "CREATE INDEX m_a_idx ON sales.m (a);"
let private idxB = "CREATE UNIQUE INDEX m_b_idx ON sales.m (b);"

let private indexes =
    [ (m, id' "m_a_idx"), idxA
      (m, id' "m_b_idx"), idxB
      (qn "sales" "other", id' "other_idx"), "CREATE INDEX other_idx ON sales.other (x);" ]

let private comment target text : Comment = { Target = target; Text = text }

let private comments =
    [ comment (CommentTarget.Relation(RelationKind.MaterializedView, m)) "the view"
      comment (CommentTarget.Column(m, id' "a")) "column a"
      comment (CommentTarget.Relation(RelationKind.Index, qn "sales" "m_a_idx")) "index a"
      comment (CommentTarget.Relation(RelationKind.Table, qn "sales" "other")) "not ours"
      comment (CommentTarget.Column(qn "sales" "other", id' "x")) "not ours either" ]

let private rebuild i c = MaterializedViewRebuild.statement i c m declaredText

let private statements (sql: string) = sql.Split(";\n") |> List.ofArray

let private position (needle: string) (items: string list) =
    items |> List.findIndex (fun (s: string) -> s.Contains needle)

[<Fact>]
let ``the plan orders drop, create, refresh, then indexes, then comments`` () =
    let parts = (rebuild indexes comments).Value |> statements

    Assert.Equal(8, List.length parts)
    Assert.True(parts.[0].StartsWith "DROP MATERIALIZED VIEW")
    Assert.True(parts.[1].StartsWith "CREATE MATERIALIZED VIEW")
    Assert.True(parts.[2].StartsWith "REFRESH MATERIALIZED VIEW")
    Assert.True(position "m_a_idx ON" parts < position "COMMENT ON" parts)
    Assert.True(position "m_b_idx ON" parts < position "COMMENT ON" parts)
    Assert.True(parts |> List.skip 3 |> List.take 2 |> List.forall (fun s -> s.Contains "INDEX"))
    Assert.True(parts |> List.skip 5 |> List.forall (fun s -> s.StartsWith "COMMENT ON"))

[<Fact>]
let ``each declared index is re-created and another table's is not`` () =
    let parts = (rebuild indexes comments).Value |> statements

    Assert.Contains(idxA.TrimEnd(';'), parts)
    Assert.Contains(idxB.TrimEnd(';'), parts)
    Assert.DoesNotContain(parts, fun s -> s.Contains "other_idx")

[<Fact>]
let ``each declared comment on the view, its columns and its indexes is re-applied`` () =
    let parts = (rebuild indexes comments).Value |> statements

    Assert.Contains("COMMENT ON MATERIALIZED VIEW \"sales\".\"m\" IS 'the view'", parts)
    Assert.Contains("COMMENT ON COLUMN \"sales\".\"m\".\"a\" IS 'column a'", parts)
    Assert.Contains("COMMENT ON INDEX \"sales\".\"m_a_idx\" IS 'index a'", parts)
    Assert.DoesNotContain(parts, fun s -> s.Contains "not ours")

[<Fact>]
let ``a view with no declared indexes or comments is rebuilt exactly as before`` () =
    Assert.Equal(MaterializedViewSql.replace m declaredText, rebuild [] [])
    Assert.Equal(MaterializedViewSql.replace m declaredText, rebuild [ (qn "sales" "other", id' "i"), "CREATE INDEX i ON sales.other (x);" ] [])

[<Fact>]
let ``a view declared WITH NO DATA gets its indexes without a refresh`` () =
    let sql =
        (MaterializedViewRebuild.statement indexes [] m "CREATE MATERIALIZED VIEW sales.m AS SELECT 1 AS a WITH NO DATA;").Value

    Assert.DoesNotContain("REFRESH", sql)
    Assert.Contains("m_a_idx", sql)

[<Fact>]
let ``the rebuild is deterministic and ends without a trailing separator`` () =
    let once = (rebuild indexes comments).Value

    Assert.Equal(once, (rebuild indexes comments).Value)
    Assert.False(once.EndsWith ";")
    Assert.Equal(1, statements once |> List.filter (fun s -> s.StartsWith "DROP") |> List.length)

[<Fact>]
let ``the PostgreSQL statement for a replacement carries the declared indexes and comments`` () =
    let inputs =
        { Inputs.between (snapshot []) (snapshot []) with
            Declarations = [ m, declaredText ]
            IndexDeclarations = indexes
            DeclaredComments = comments }

    let sql = PostgresDdl.statement (PostgresDdl.sources inputs) (ReplaceMaterializedView m)

    Assert.Equal(rebuild indexes comments, sql)

// ---- shadow rendering ------------------------------------------------------

[<Theory>]
[<InlineData("SELECT 1 WITH NO DATA", "SELECT 1")>]
[<InlineData("SELECT 1\n  with data", "SELECT 1")>]
[<InlineData("SELECT 1", "SELECT 1")>]
[<InlineData("SELECT 'x WITH DATA' AS c", "SELECT 'x WITH DATA' AS c")>]
let ``the data clause is removed from a shadow body and nothing else`` (body: string, expected: string) =
    Assert.Equal(expected, ShadowNormalisation.stripDataClause body)
