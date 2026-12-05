# GitHub Copilot Semantic Model Instructions for pgproj

These instructions tell GitHub Copilot how to safely modify semantic passes
without breaking the meaning of the semantic model or the compiler pipeline.

---

## 1. Semantic Model Invariants (Do Not Break)

Copilot must preserve the meaning of:

- DatabaseModel
- TableDefinition
- ColumnDefinition
- ConstraintDefinition
- IndexDefinition
- FunctionDefinition
- ViewDefinition
- TypeDefinition
- ExpressionNode
- SemanticDiagnostic

Copilot must not:
- rename fields
- remove fields
- change field types
- change semantic meaning

---

## 2. Semantic Passes

Copilot must preserve the behavior of:

- DeclarationPass
- ColumnPass
- ConstraintPass
- ExpressionMappingPass
- DeepDependencyPass
- TypeResolutionPass
- SemanticBinder
- ExpressionNormalizationPass
- ExpressionSemanticBindingPass
- ViewSemanticPass

Copilot may:
- improve performance
- improve readability
- add diagnostics
- fix bugs

Copilot must not:
- change pass ordering
- remove passes
- merge passes unless explicitly instructed

New passes, and steps that run on the syntax trees before the passes (as `SearchPathQualifier`, `AlterTableColumnApplier`,
`ConstraintNameAssigner`, and `TypedTableExpansion` do), may be added when a gap needs one, provided no existing pass changes
its behavior or its position relative to the others, and none is removed or merged. (Confirmed by the user, 2026-09-30.)

---

## 3. Expression Semantics

Copilot must preserve:
- normalized expression behavior
- identifier binding behavior
- expression comparison behavior

Copilot may:
- improve normalization
- improve binding diagnostics

### Normalization is part of the definition of done

Whenever Copilot adds a new field to a definition record (`ColumnDefinition`, `ViewDefinition`,
`ConstraintDefinition`, `IndexDefinition`, `FunctionDefinition`, and similar), the work is **not
complete** until that field is canonicalized for comparison in the same change. Deferring this to
later cleanup is not permitted.

For each new field, make an explicit decision:

- **Order-insensitive collection** (constraint column sets, referenced columns, privileges) — sort
  with a stable `StringComparer.Ordinal` key.
- **Order-sensitive collection** (index key columns, primary key column order, function parameter
  order) — do **not** sort. The order carries meaning. Preserve it and assert so in a test.
- **Identifier-valued** — case-canonicalize consistently with existing identifier handling.
- **Expression-valued** (view bodies, CHECK text, defaults) — route through
  `ExpressionNormalizationPass.NormalizeExpression` and compare the normalized form, never raw text.

The goal is that two semantically identical schemas never produce a diff because of formatting,
identifier casing, or ordering within an order-insensitive collection.

### Lossy normalization must preserve the raw value

Normalization serves two different goals that pull in opposite directions. *Resolution* wants to be
aggressive (`varchar(10)` and `varchar(20)` both resolve to `varchar`). *Comparison* wants to be
conservative (`varchar(10)` → `varchar(20)` is a real change). A single normalized string cannot
serve both.

When canonicalization discards semantically meaningful detail — type modifiers, precision, scale,
collation — Copilot must **keep the raw value and add the canonical form alongside it**, never
overwrite it. The established pattern in this codebase is
`ColumnDefinition.RawDefaultExpression` paired with `ColumnDefinition.NormalizedDefaultExpression`.
Follow that shape.

Where a flattened canonical string would be lossy, prefer a structured decomposition (for types:
base type, modifiers, array-ness) so that equality can be evaluated per component.

A normalizer written for resolution must not be reused as a comparison key without checking what it
discards. Specifically, `TypeResolutionPass.NormalizeTypeReference` strips array suffixes, type
modifiers, and the `pg_catalog.` prefix; it is correct for lookup and unsafe for diffing.

This requirement does not license changing pass ordering or existing normalization semantics; it
means extending the existing passes to cover newly added data.

Copilot must not:
- change semantic meaning of expressions

---

## 4. Dependency Extraction

Copilot must preserve:
- ReferencedTables
- ReferencedColumns
- ReferencedTypes
- ReferencedFunctions

Copilot may:
- improve extraction logic
- add missing cases

Copilot must not:
- change dependency semantics

---

## 5. Adding an Object Kind

The template G-127 to G-139 followed, and every kind since. All of it additive (`init` properties, new collections); never a positional parameter on an
existing record (§6). (Moved here from the maintainer's gap analysis on 2026-12-03.)

1. **Parser:** a `*Node` (`src/PgProj.Parser`), read in `PgQueryParser` from the statement's tree (dump the tree first with a scratch test calling
   `PgQueryParser.TryParseStatementsJson` by reflection, then delete it), an accessor on `SqlSyntaxTree`, removed from `UnmodeledStatementReader.StatementKinds`
   and added to `ModeledStatements` (or the `DefineStmt`/`CommentStmt` special cases). A schema-scoped kind gets its default schema in `DefaultSchema`. A clause
   of an existing statement that you now read is moved from the ignored table to the read table of `ClauseCoverage` (G-227), so the tables stay true (an ignored
   entry for a field that is now read does not warn, so nothing else catches a stale one; `ClauseCoverageTests` only checks that each ignored entry has a reason
   and names a known node type). A later `ALTER` that changes an object is folded onto it before the passes by a marker node and an applier
   (`AlterTableColumnApplier`, `AlterDomainCheckApplier`, `AlterPublicationApplier`); the marker needs entries in `DefaultSchema`, `SearchPathQualifier`, and
   `UnmodeledStatementReader`.
2. **Model:** a `*Definition` (`ISemanticNode`) in `src/PgProj.Semantics`, a `DatabaseModel` collection with `Empty`, `TryGet*`, and `GetAllNodes`;
   `DeclarationPass` (`Declare*`/`Map*`, duplicates are errors through `AddDefinition`); normalization in `SemanticDiffNormalizationPass` (§3); `SearchPathQualifier`
   and `SearchPathValidationPass` when it names types, functions, or relations; dependencies through `ReferencedTables/Types/Functions/Operators` (and
   `ReferencedViews`), which `DependencyAnalyzer` turns into edges; `QueryBodyBindingPass` when its body is SQL.
3. **Diff:** `DiffResult` (`Added/Removed/Modified`), `DiffEngine.Diff*` and `Build*ModificationDetails`, `ChangeNodeKind` and `ChangeRecord.MapKind`.
4. **Deploy:** `CreateOperation`, `DropOperation`, `AlterOperation` (or `ScriptGenerator.IsDropAndRecreateObject` for a kind with no ALTER), the destructive rule in
   `OperationBatch` (the recreated-NodeIds set keeps a drop-and-create from being destructive), and, when something may use the object, add it to
   `droppedRoutines` and the allowed rebuild types in `ScriptGenerator`. A statement only a superuser can run goes on `SuperuserStatements`' list.
5. **Live read and `init`:** a `Read*Async` in `LiveDatabaseModelLoader` (exclude what PostgreSQL ships, `oid >= 16384`, and extension-owned objects, `pg_depend`
   `deptype 'e'`; scope by `schemas` with `CreateCommand(sql, connection, scopeSchemas)`), a snapshot record, a statement builder, the snapshot text in
   `GenerateSnapshotSql`, and the scaffold file in `BuildScaffoldFiles`; the kind's entry removed from `InitProjectFile.UnreadObjectKinds` (`src/PgProj.Engine`;
   `InitCommand.UnreadObjectKinds` is the CLI's copy for its help and notice), with the same entry removed from the expected list in
   `InitCommandTests.HelpNamesEveryObjectKindInitCannotRead`, and the Docker `InitCommandEndToEndTests` assertion on the notice must name a kind that is still unread.
6. **Tests at every layer**, as `copilot-tests.md` §7 lists.
7. **Docs:** a page in `docs/notes/` listed in its index, `supported-objects.md` and `unmodeled-statements.md`, `docs/commands.md` (the list of unread kinds in
   the `init` section; `InitCoverageListTests` checks it), `pgproj.json.md` (the `schemas` scoping sentence), and `CHANGELOG.md`.

**The fidelity boundary.** The live model is rebuilt by re-parsing generated snapshot SQL through the project parser
(`LiveDatabaseModelLoader.GenerateSnapshotSql`, read back with `BuildModelFromSnapshotSql`), so a detail is comparable only when the catalog reader, the snapshot
renderer, the parser, the semantic model, the diff engine, and the deploy layer all preserve it. `init`'s scaffold (`BuildScaffoldFiles`) is the same text written
to files. New support always starts by reading more from PgQuery's JSON, then models it, then diffs and deploys it.

### Mechanisms to reuse

| Need | Mechanism |
|---|---|
| Compare something PostgreSQL rewrites | `RolledBackRendering` (savepoint per object inside a transaction that is always rolled back) with a `Server*Renderer` per kind in `src/PgProj.Core` (`View`, `RoutineBody`, `Default`, `GeneratedExpression`, `IndexPredicate`, `PartitionBound`, `CheckConstraint`, `DomainCheck`, `Rule`, `Policy`, `TriggerCondition`); the live side carries the rendering it was read with. A role without the privilege falls back to comparing text. Each transaction comes from `RenderingTransaction.BeginAsync` (its `lock_timeout`, `--lock-timeout` or 2s, G-358); a renderer that drops a live object (`Rule`, `Policy`, `TriggerCondition`) uses a transaction per object (`View` keeps one, since its column renames feed later rounds). Every renderer passes its `LiveComparison`'s `RenderingLockWaits`, a name for each object, and the live table when it touches one: a lock not granted is recorded there, later renderings on that table are skipped, and the run warns about what was left without a rendering. |
| Take dependents out of the way of a drop or retype, and put them back | `LiveDatabaseModelLoader.ReadDependenciesAsync` and `ReadRoutineDependenciesAsync` read `pg_depend` into `LiveDependency` (`ReferencedKind`: `relation`, `routine`, `operator`); `ScriptGenerator.FindDependentRebuilds` decides, `BlockedOperation` refuses what the project does not have. |
| A column list for something that copies another's columns | `PartitionColumnInheritancePass` (partitions), `TypedTableExpansion` (typed tables). |
| Comparison form of an expression | `NormalizeTreeExpression` / `TriggerWhenConditionCanonicalizer`; a comparison-only form beside the raw one (§3). |
| Reading names from an expression | `ExpressionAstReader`, `QueryAstReader` (columns, functions, types, operators), then `OperatorReferences` (by operand types where an `OperandScope` makes them known, G-407), `AggregateReferences`, `FunctionReferences` to resolve them. |
| Refuse a PostgreSQL-18-only construct on an older server | `ServerFeatureRequirements`. |
| A flag the project may leave unsaid (cluster, replica identity, trigger and rule state, a NOT NULL name) | Compare it only when the project states it, and one way where the unsaid state is the default; the precedents are G-255, G-256, G-257, G-259, G-260, G-235. |
| Find what a change drops silently | `ClauseCoverage` (G-227) warns about an unread clause; the differential harness `tools/diffqa` (regression SQL, `pg_dump`, `init`, `publish`, compare) finds the rest (`tools/diffqa/README.md`). |
| Objects that read each other (a view cycle) | `DependencyAnalyzer.TryBreakViewCycle` and `ScriptGenerator.BreakViewCycles` create one view from a placeholder; `DependencyGraph.SplitViews`. |
| Create objects in the order PostgreSQL numbers or adopts them | `DependencyAnalyzer.AddForeignKeyNumberOrderDependencies` (foreign key clones), the PK/UNIQUE partition ordering, and an index made first on a partition (G-237). |
| A partition that needs its own columns | `TableDefinition.PartitionKeepsOwnColumns` (G-264): created with its columns and attached, not `PARTITION OF`. |

---

## 6. Pitfalls

Frequent, high-cost failure modes specific to this codebase.

- **Do not add parameters to existing records.** `ColumnDefinition`, `ViewDefinition`, `ConstraintDefinition`, and friends have long positional parameter
  lists consumed across many layers. Add `init` properties instead. (An interface member that only some kinds have is added as a default interface member:
  `ISemanticNode.ReferencedOperators`.)
- **Do not conflate `IdentityGeneration` with `IsGenerated`.** Identity columns use a sequence; generated columns evaluate an expression. They are orthogonal.
- **Do not reuse `ReferencedColumns` for structural data.** Those lists carry dependency-tracking semantics and are normalized and sorted. Index key order and
  PK column order are structural and are stored separately.
- **Read a parse tree with `PgQueryJson.Parse` (or `PgQueryJson.DocumentOptions`), never a bare `JsonDocument.Parse`,** whose 64-level default drops an
  ordinary statement; recursive work on trees runs inside `PgQueryParser.Parse` or `SemanticPipeline.Execute`, which use `LargeStack`, or wraps itself in
  `LargeStack.Run` (G-272).
- **Prefer `TryGetDirectProperty` over `TryFindPropertyRecursive`** when reading pg_query JSON. Recursive lookups can match nested unrelated nodes.
- **Verify generated SQL survives `SqlStatementSplitter.Split`.** Function bodies with embedded semicolons are the main hazard; assert statement counts in tests.
- **Ordering must remain deterministic.** Diff and script output stability is a hard invariant.
- **Every new structural field needs a normalization decision, made explicitly** (§3). Adding a field without one is the most likely way to introduce
  phantom diffs.
- **Key a schema-less kind with a prefix** (`cast:(...)`, `rule:schema.table.name`, `publication:name`, `event trigger`): the dependency graph is keyed by
  `ISemanticNode.Key` across every kind, and two kinds with the same key shape would merge. An aggregate is the exception on purpose: it is keyed as a routine,
  because PostgreSQL gives an aggregate and a function one namespace.
- **A definition's `Name` is the bare name** (`mysum`), never `schema.name`; the schema is `SchemaName`.
- **Build a key from names with `SqlIdentifiers.KeyPart`/`JoinKey`, and split one with `SplitKey`/`TrySplitLastKeyPart`** (or `DatabaseModel.CreateKey`,
  `CreateColumnKey`, `QualifyKey`), never with `$"{a}.{b}"`, `Split('.')`, or `LastIndexOf('.')` (G-376). A key part is the name as it is, except that a
  name with a `.` or a `"` in it, or white space at either end, is quoted (`"a.b".c`, `public." t"`); every other name, mixed case and inner spaces
  included, is written bare, so its key is what it always was. Never trim a name: `" t"` and `t` are two objects. `CreateKey` quotes the name it is
  given, so a tail already in key form (`table.constraint`, a reference) goes through `QualifyKey` instead.
- **A comparison-only form is added beside the written one**, never replacing it: the statement text deploys, the normalized form compares. A live object
  carries the rendering it was read with (`Server*Rendering`) and the project's is rendered by the server when both exist.
- **A drop and a create under one `NodeId` is not destructive**: `OperationBatch` decides that with the set of recreated `NodeId`s; a new kind that is dropped
  and created again must be added to it, or every modification will need `--allow-destructive`.
- **A marker node for a later `ALTER` needs three registrations** (`DefaultSchema`, `SearchPathQualifier`, `UnmodeledStatementReader`), and a clause you start
  reading must come off `ClauseCoverage`'s ignored table.
- **PostgreSQL's own rules have cost test rewrites:** `CREATE OPERATOR` names ending in `+` or `-` need another symbol (`+#+`, not `+++`); a column list is not
  allowed in a publication with `TABLES IN SCHEMA`; a moving aggregate must return the plain aggregate's type.
- **The G-106 tests use one unmodeled statement kind as their example** (`CREATE TEXT SEARCH CONFIGURATION`; two Parser tests use `CREATE FOREIGN DATA WRAPPER`);
  when that kind is modeled, those tests need another example.

---

# End of Copilot Semantic Instructions
