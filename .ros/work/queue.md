# Work Queue

| ID | Work | Status | Tags | Priority |
|---|---|---|---|---|
| ECHELON-UPGRADE-2026-09-21 | Reconcile current Echelon engineering capabilities | complete | tooling,ordo,ros,limen | high |
| FOUNDATIONS-PARITY | FOUNDATIONS-PARITY | complete |  |  |
| LIMEN-0-7-0 | LIMEN-0-7-0 | complete |  |  |
| LIMEN-0-7-0-FND | LIMEN-0-7-0-FND | complete |  |  |
| ROS-INSTALL-2-0-1-main-78-1 | ROS-INSTALL-2-0-1-main-78-1 | complete |  |  |
| STRATA-QUAL-001 | STRATA-QUAL-001 | complete |  |  |
| STRATA-QUAL-002 | STRATA-QUAL-002 | complete |  |  |
| WI-0001 | Install State-Directed Engineering (SDE) v1.1.1 methodology inputs | complete | tooling, methodology | medium |
| WI-0002 | Convert Strata design notebook into ROS requirements, decisions, experiments and work items | complete | strata, planning, requirements | high |
| WI-0003 | S1: Strata four-tier F# solution skeleton with mechanical architecture check | complete | strata, slice-s1 | high |
| WI-0004 | S1: canonical semantic model for PostgreSQL schema objects | complete | strata, slice-s1 | high |
| WI-0005 | S1: PostgreSQL catalog introspection adapter | complete | strata, slice-s1 | high |
| WI-0006 | S1: deterministic semantic snapshot serialization | complete | strata, slice-s1 | medium |
| WI-0007 | S2: PostgreSQL parser adapter over pgsqlparser | complete | strata, slice-s2 | high |
| WI-0008 | S2: lexical scope resolution over the parse tree | complete | strata, slice-s2 | high |
| WI-0009 | S2: reference extraction with explicit resolution states | complete | strata, slice-s2 | high |
| WI-0010 | S2: effect classification by consequence | complete | strata, slice-s2 | medium |
| WI-0011 | S2: SQL corpus indexing with provenance | complete | strata, slice-s2 | medium |
| WI-0012 | S3: dependency and relationship graph with evidence | complete | strata, slice-s3 | medium |
| WI-0013 | S3: targeted retrieval queries and CLI output | complete | strata, slice-s3 | medium |
| WI-0014 | Spike B remainder: live-server binding comparison | complete | strata, spike | high |
| WI-0015 | Record engineering metrics and SDE routing artefacts for the first Strata increment | complete | strata, documentation | medium |
| WI-0016 | Record final metrics and routing artefacts for slices S1-S3 | complete | strata, documentation | medium |
| WI-0017 | S2/S3: index a SQL corpus from disk and build observed relationships from real data | complete | strata, slice-s3 | high |
| WI-0018 | Report unsupported join shapes as explicit analysis gaps | complete | strata, honesty | high |
| WI-0019 | Surface parser/server dialect divergence as a first-class analysis state | complete | strata, honesty | high |
| WI-0020 | Spike D: measure agent context cost of Strata retrieval versus raw corpus | complete | strata, spike | high |
| WI-0021 | Reduce repeated scope overhead without weakening the safety property | complete | strata, optimisation | high |
| WI-0022 | Evaluate whether targeted retrieval loses information the raw context has | complete | strata, spike | high |
| WI-0023 | Spike D correctness half: run agents under both conditions | complete | strata, spike | high |
| WI-0024 | Spike D-2: does Strata help with cross-module seam errors? | complete | strata, spike | high |
| WI-0025 | Column-level reader tracking: answer 'what breaks if I drop this column' | complete | strata, slice-s3 | high |
| WI-0026 | Spike D-3: seam correctness at a scale where reading everything is infeasible | complete | strata, spike | high |
| WI-0027 | Correct the indexing-time figure in the scale evidence records | complete | strata, documentation | low |
| WI-0028 | Spike D-4: messy corpus — unqualified names, shadowing, dynamic SQL, cross-schema collisions | complete | strata, spike | high |
| WI-0029 | Build a deterministic pre-deployment gate and test HY-STRATA-2026-6F14 | complete | strata, slice-s4 | high |
| WI-0030 | Profile and fix indexing cost: single-pass extraction and hand-written gap formatting | complete | strata, performance, profiling | high |
| WI-0031 | Qualified operator reported as both a join and an unmodelled shape | complete | strata, parser, correctness | medium |
| WI-0032 | Record Q-003 decision: desired state is DACPAC-style object files | complete | strata, desired-state, decision | high |
| WI-0033 | Survey the declarative schema landscape and candidate fixtures | complete | strata, competitive-landscape, fixtures | high |
| WI-0034 | Slice V: validate candidate SQL against the schema (PR-018) | complete | strata | high |
| WI-0035 | Slice P: strata.json project file and desired-state loader (PR-025) | complete | strata | high |
| WI-0036 | Slice D: diff desired against actual with dry-run output (PR-022, PR-023) | complete | strata | high |
| WI-0037 | Slice X: execute a plan against the database (PR-024) | complete | strata | high |
| WI-0038 | Requirements and decisions for validation and deployment capabilities | complete | strata, requirements | high |
| WI-0039 | Record PostgreSQL-only scope and the dialect port's known leaks | complete | strata, dialect, scope | medium |
| WI-0040 | Make the project manifest optional and require opt-in for removals | complete | strata, project | high |
| WI-0041 | Validate SQL routine bodies instead of reporting them unverifiable | complete | strata, validation | high |
| WI-0042 | Probe diff coverage: false clean on constraints, 96% of tables uncreatable | complete | strata, diff, coverage | high |
| WI-0043 | Compare constraints and defaults; report what cannot be compared | complete | strata, diff | high |
| WI-0044 | Create tables from the declaring file; canonicalise serial pseudo-types | complete | strata, deployment | high |
| WI-0045 | Views and routines as desired state; disclose uncompared indexes | complete | strata, desired-state | high |
| WI-0046 | Compare view definitions by normalising declared DDL through the server | complete | strata, diff | high |
| WI-0047 | Compare routine bodies directly from prosrc | complete | strata, diff | high |
| WI-0048 | Compare default and check expressions via shadow normalisation | complete | strata, diff | high |
| WI-0049 | Rename detection via -- strata:renamed_from (Q-004) | complete | strata, rename | high |
| WI-0050 | Indexes as desired state | complete | strata, desired-state | high |
| WI-0051 | Triggers as desired state | complete | strata, desired-state | high |
| WI-0052 | Table creations are not ordered by foreign key | complete | strata, diff | high |
| WI-0053 | The live test fixture is not reproducible | complete | strata, testing | medium |
| WI-0054 | An unnamed constraint never converges | complete | strata, diff | high |
| WI-0055 | apply has no way to accept a requires-approval finding | complete | strata, deployment | high |
| WI-0056 | Reference data as desired state | complete | strata, desired-state | high |
| WI-0057 | A declared row colliding with an undeclared deployed row is caught late | complete | strata, reference-data | medium |
| WI-0058 | Constraint differences cannot be applied | complete | strata, diff | high |
| WI-0059 | CI builds nothing and runs no tests | complete | strata, ci | high |
| WI-0060 | Every PR commit ran CI twice | complete | strata, ci | medium |
| WI-0061 | ros work complete does not update queue.md when an item is captured and completed in the same run | complete | ros, tooling | low |
| WI-0062 | CLI help claims narrower behaviour than the code has | complete | strata, docs | low |
| WI-0063 | Record metrics for the validation and deployment increment | complete | strata, metrics | medium |
| WI-0064 | Strata cannot create a schema | complete | strata, desired-state | high |
| WI-0065 | Sequences as desired state | complete | strata, desired-state | high |
| WI-0066 | Grants as desired state | complete | strata, desired-state | high |
| WI-0067 | A column-level GRANT was widened to the whole table | complete | strata, security | high |
| WI-0068 | Awkward-forms corpus: the server as oracle for declaration reading | complete | testing, postgres, er-008 | high |
| WI-0069 | Schema and routine grants as desired state | complete | postgres, privileges, er-008 | high |
| WI-0070 | Attribute the awkward-forms corpus fixtures to a work item | complete | ros, process | medium |
| WI-0071 | State each awkward-forms fixture's contract in the file itself | complete | ros, process | medium |
| WI-0072 | Make local ROS validation match CI's scope | complete | ros, ci | high |
| WI-0073 | Column-level privileges as desired state | complete | postgres, privileges, er-008 | high |
| WI-0074 | SchemaDiff.run took sixteen positional arguments, two of them transposable | complete | refactor, safety | high |
| WI-0075 | Report row-level security instead of not looking at it | complete | postgres, security, er-008 | high |
| WI-0076 | Row-level security policies as desired state | complete | postgres, security, er-008 | high |
| WI-0077 | Extensions as desired state | complete | postgres, er-008 | medium |
| WI-0078 | Destructive changes never receive an Allow verdict | complete | strata | high |
| WI-0079 | Require an explicit include list in strata.json | complete | strata | high |
| WI-0080 | Derive the managed schema set from directory names and remove managedSchemas | complete | strata | high |
| WI-0081 | Project adoption and reconciliation commands | complete | strata | medium |
| WI-0082 | Hoist shadow normalisation out of the CLI ahead of the compile split | complete | strata | high |
| WI-0083 | strata compile emits a deployable artifact | complete | strata | high |
| WI-0084 | strata deploy reads an artifact rather than the source tree | complete | strata | high |
| WI-0085 | strata validate against an artifact, with no database | complete | strata | medium |
| WI-0086 | strata drift reports whether a server still matches an artifact | complete | strata | low |
| WI-0087 | Type-check queries with PREPARE | complete | strata | medium |
| WI-0088 | Declared project invariants as compile-time checks | complete | strata | low |
| WI-0089 | Sign the compiled artifact | complete | strata | low |
| WI-0090 | Record the compile/deploy design decisions | complete | strata, decisions | high |
| WI-0091 | Correct the RLS disclosure that claims policies are not compared | complete |  | medium |
| WI-0092 | A view whose AS is followed by a newline is silently never compared | complete |  | high |
| WI-0093 | The awkward-forms corpus cannot see a comparison that silently did not happen | complete |  | high |
| WI-0094 | normalisePolicies rewrites the table name by blind string replacement | complete |  | medium |
| WI-0095 | A view with a column-alias list never converges | complete |  | high |
| WI-0096 | No harness for running the CLI as a process | complete |  | medium |
| WI-0097 | A generated column never converges | complete |  | high |
| WI-0098 | Enum and domain types cannot be declared | complete |  | high |
| WI-0099 | Domain types cannot be declared | complete |  | medium |
| WI-0100 | A resolved field that reaches no consumer compiles clean | complete |  | medium |
| WI-0101 | A materialized view's definition is never compared | complete |  | medium |
| WI-0102 | No usage documentation for Strata or for agents driving it | complete |  | medium |
| WI-0103 | The rules the documentation was written under are not written down | complete |  | medium |
| WI-0104 | Repin foundations verifier to praxis a95dbf2; Limen 0.7.1; restoration baselines Forma 0.4.1 and Limen 0.7.1 | complete |  | medium |
| WI-0105 | Move strata to Praxis 3.7.1 (ROS -> Praxis rename) and Ordo 1.4.0 | complete | praxis, ordo, toolchain | medium |
| WI-0106 | Move strata to Ordo 1.4.1 | complete | ordo, toolchain | medium |
| WI-0107 | WI-0107 | complete |  |  |
| WI-0108 | Move strata to Praxis 3.7.2 and Visual Engineering 1.0.1 via conditor upgrade --current | complete | praxis, toolchain, conditor | medium |
| WI-0109 | Deploy real application schemas: array types, extension schema, view/routine order, index shape | complete | deploy, correctness | high |
| WI-0110 | Model database object comments (COMMENT ON) and compare partial-index WHERE predicates by normalized content | complete |  | medium |
| WI-0111 | Release Strata 0.1.0 as a self-contained native CLI through the Echelon Registry | complete |  | medium |
| WI-0112 | Plan and apply in-place CHECK widening and routine redefinition on an existing database (strata#28) | complete | deploy,correctness | high |
| WI-0113 | Move strata to Ordo 1.5.0 via echelon-current 1.3.0 (conditor upgrade --current) | complete |  | medium |
| WI-0114 | Upgrade Limen from 0.7.1 to 0.9.0 (echelon-current) | complete |  | medium |
| WI-0115 | Upgrade Aegis 1.0.0 -> 2.0.0 (echelon-current 1.40.0) | complete |  | medium |
| WI-0116 | Upgrade Aegis 2.0.1 -> 2.0.2 (detached capture no longer blocks) | complete |  | medium |
| WI-0117 | Upgrade to echelon-current 1.42.0 (Praxis 3.25.0, Ordo 1.20.0) | complete |  | medium |
| WI-0118 | Upgrade to echelon-current 1.43.0 (Praxis 3.25.0 -> 3.26.0) | complete |  | medium |
| WI-0119 | Move echelon-foundations workflow Praxis pin from a95dbf2 to the v3.26.0 release commit 7427d15 | complete |  | medium |
| WI-0120 | Replacing a materialized view (WI-0101) drops its indexes and comments; re-create the declared ones in the same plan, after the REFRESH, and verify against a live PostgreSQL | complete |  | medium |
| WI-0121 | Strata 0.1.2: classify ADD COLUMN NOT NULL without default as requiring approval (strata#40); emit table checks in deterministic order (strata#39); bump to 0.1.2 | complete |  | medium |
| WI-0122 | Apply enforces declared invariants; add an application-role invariant | complete |  | medium |
| WI-0123 | PUBLIC holds EXECUTE on new functions unless it is revoked: decide how Strata surfaces it | captured |  | medium |
| WI-0124 | Test statement-effect rules that no test checked | complete |  | medium |
| WI-0125 | Apply refuses rules asked for wrongly; the application-role rule covers writes on views | complete |  | high |
| WI-0126 | strata.json silently ignores a misspelled key or a value of the wrong type | complete |  | high |
