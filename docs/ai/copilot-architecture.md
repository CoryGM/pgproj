# GitHub Copilot Architecture Instructions for pgproj

This file describes the architectural boundaries of the pgproj system. Copilot
must respect these boundaries when modifying code, fixing bugs, or refactoring.

---

## 1. Pipeline Overview (Do Not Break)

The pgproj pipeline consists of:

1. Parser (PgProj.Parser)
2. Semantic Passes (PgProj.Semantics)
3. Dependency Graph (PgProj.Dependencies)
4. Diff Engine (PgProj.Diff)
5. Deployment (PgProj.Deploy)
6. Engine (PgProj.Engine): the pipeline as a library (G-309). It reads a project's files only through `IProjectFileSource` and returns
   results; it has no console, no `System.CommandLine`, and no exit codes. A front end (the CLI, an editor, a web API) calls the engine
   and renders what it returns.
7. CLI (PgProj.Cli), the reference shell over the engine (§3)

Copilot must preserve this structure and the Parser → Semantic → Dependencies → Diff → Deploy →
Engine → CLI flow between stages. The engine's public surface (`PgProjEngine`, its requests and results, `IProjectFileSource` and its
sources) is a public shape: it changes only on purpose, through `PublicApiTests` and a `CHANGELOG.md` entry.

---

## 2. Architectural Rules

See `copilot-instructions.md` §1 (Architectural Invariants) and §2 (`pgproj.json` Contract) for
the full do-not-break list (SQL parsing, the semantic model types, dependency resolution, diff
meaning, SQL generation semantics, the CLI contract, and the `pgproj.json` contract) — it applies
to every layer above. Within those bounds, Copilot may improve performance, readability, and
diagnostics, and fix bugs, following `copilot-refactoring.md`'s safety rules.

---

## 3. Shells

A shell is a front end over the engine: the CLI, and any other (an editor extension, a language server, a web API). Copilot must follow
[`docs/shells.md`](../../shells.md) when adding or changing one, and must put no pipeline logic in a shell: a shell chooses the file source,
resolves settings and connections, calls the engine, and renders and writes what the engine returns. Whatever a shell needs that the engine does
not give it is added to the engine (on purpose, through `PublicApiTests` and a `CHANGELOG.md` entry), so every shell has it. (The user's
decision of 2026-10-20 for G-309g, #220, confirmed 2026-10-21.)

---

## 4. Key File Map

Where each concern lives. (Moved here from the maintainer's gap analysis on 2026-12-03.)

| Concern | File |
|---|---|
| SQL → AST | `src/PgProj.Parser/PgQueryParser.cs` (+ `TypeStatementReader`, the `*TextReader` classes, `Utf8Offsets`); `PgQueryJson.cs` (the options every parse tree is read with) and `LargeStack.cs` (the threads the parser and the passes run on, G-272, kept and used again since G-343: libpg_query takes a thread-local key on each thread it parses on); `SourceText.cs` (the author's text of an expression or type, from one run of the lexer per statement) and `TextPassCounter.cs` (counts those passes for tests), G-310; `SqlLexer.cs` (PostgreSQL's lexer for code that looks for words in SQL text, G-380); `SqlCaseFolding.cs` (SQL text folded for comparison only where PostgreSQL folds case, G-363); `TextClipping.cs` (shortening text without cutting a character in two, G-383); `PgQueryParser.SchemaElements.cs` (the elements of `CREATE SCHEMA`, each as a statement of its own, G-360); `PgQueryParser.ExpressionRendering.cs` (an expression's text rebuilt from its tree when the author's cannot be read, G-390); `ScriptStatementEnd.cs` (the end of a deploy script's last statement, G-379) |
| AST node shapes | `src/PgProj.Parser/*Node.cs`; `SqlSyntaxTree` (accessors per kind); `SourceRange.cs` (where a node was written, and `PlaceSlot<T>`, a place outside equality, G-309e) |
| Which statements are modeled or warned about | `src/PgProj.Parser/UnmodeledStatementReader.cs` |
| Default schema for unqualified names | `src/PgProj.Parser/DefaultSchema.cs`; `src/PgProj.Semantics/SearchPathQualifier.cs`, `SearchPathValidationPass.cs` |
| Semantic model types | `src/PgProj.Semantics/*Definition.cs` (each with its `Location`, G-309e); `DatabaseModel.cs`; `SemanticPlaces.cs` (a place by key, a missing type's place) |
| Pass orchestration (and the tree steps before it) | `src/PgProj.Semantics/SemanticPipeline.cs`; `src/PgProj.Semantics/TypedTableExpansion.cs`; `src/PgProj.Parser/AlterTableColumnApplier.cs`; `src/PgProj.Parser/ConstraintNameAssigner.cs`; `src/PgProj.Parser/BaseTypeApplier.cs` (a base type's shell taken out, a shell alone warned about, G-267); `src/PgProj.Semantics/BaseTypeSupport.cs` (the edge from a support function to its type, which a shell stands in for); `src/PgProj.Parser/OwnTableQualifiers.cs` (a column named with its own table read without it, in the trees and in the text a renderer adds to a table's copy, G-457) |
| Foreign data (G-132, G-133) | `src/PgProj.Parser/PgQueryParser.ForeignData.cs` (and the misplaced-variable error; foreign tables, option changes), `AlterTableNodes.cs` (`AlterTableColumnOptionsNode`), `src/PgProj.Semantics/ForeignTableCheckPass.cs`, `ScriptGenerator.Dependents.cs` (`IsCarriedWithForeignTable`), `ScriptVariables.MarkSlots`; `src/PgProj.Semantics/ForeignDataDefinitions.cs`, `ForeignOptions.cs` (the comparison rule); `src/PgProj.Deploy/ForeignDataSql.cs`, `ApplySecretsOperation.cs`; `src/PgProj.Core/LiveDatabaseModelLoader.ForeignData.cs` |
| Declarations | `src/PgProj.Semantics/DeclarationPass.cs` |
| Checks of what PostgreSQL would refuse, and settings copied from another object | `src/PgProj.Semantics/CollationSourcePass.cs` (a collation made `FROM` another of the project's gets the settings it copies, G-397); `PublicationRowFilterCheckPass.cs` (what PostgreSQL refuses in a row filter, G-398); `PublicationReplicaIdentityCheckPass.cs` (a row filter on a column outside the replica identity, G-402); `SequenceLiteralCheck.cs` (a sequence named in `nextval('s')` or a `regclass` literal that cannot be found, G-386) |
| Resolving a column reference (G-314) | `src/PgProj.Semantics/ColumnKeyLookup.cs`: the model's columns by key and by `table.column`, built once per run of a pass; a scan of every column per reference made a pass quadratic |
| Normalization (comparison forms) | `src/PgProj.Semantics/SemanticDiffNormalizationPass.cs`; `ExpressionNormalizationPass.cs`; `RoutineTypeNames.cs`; `ColumnTypeNormalizer.cs` |
| Reading what an expression or body uses | `ExpressionAstReader.cs`, `QueryAstReader.cs`, `QueryBodyBindingPass.cs`, `DeepColumnDefaultPass.cs`, `DeepIndexExpressionPass.cs`, `DeepConstraintMappingPass.cs`, `DeepTypeStructurePass.cs`; resolvers `FunctionReferences.cs`, `AggregateReferences.cs`, `OperatorReferences.cs` (an operator matched by its operand types where they are known, G-407: `OperatorUse.cs` the use and its operands, `OperandScope.cs` what an expression's names stand for, `BuiltInOperators.cs` PostgreSQL's own operators); `ExpressionReferences.cs` (the functions, cast types and operators a set of expression trees names, for ordering, G-370); `ObjectNameLiterals.cs` (the objects named in a string literal, `nextval('s')` and the `reg*` literals, for ordering and the missing-reference check, G-373, G-386) |
| Dependency edges | `src/PgProj.Dependencies/DependencyAnalyzer.cs` |
| Diff comparison | `src/PgProj.Diff/DiffEngine.cs`; `ChangeRecord.cs` (`ChangeNodeKind`); `DiffResult.cs` |
| CREATE / ALTER / DROP SQL | `src/PgProj.Deploy/CreateOperation.cs`, `AlterOperation.cs`, `DropOperation.cs` |
| Script assembly, ordering, rebuild-around | `src/PgProj.Deploy/ScriptGenerator.cs`, `ScriptGenerator.Dependents.cs`; destructive classification `OperationBatch.cs`; `ColumnTextCasts.cs` (the column moves with no cast, which go through text: enum to enum, range to range, G-389); `CompositeColumnMove.cs` (where each field of a composite value rebuilt by name comes from, G-395) |
| Statement splitting | `src/PgProj.Deploy/SqlStatementSplitter.cs` |
| Tenants (G-290) | `src/PgProj.Core/PgProjectTenants.cs` (the `tenants` block), `TenantFileReader.cs` (the CSV file), `PgProjectLoader.ReadTenants`; `src/PgProj.Semantics/TenantTemplateCheck.cs` (what the template and the shared project may write); `DatabaseModel.SchemaSearchPaths`/`SearchPathFor` and `SqlSyntaxTree.SearchPath` (a schema's own search path); `src/PgProj.Engine/ProjectModelBuilder.cs` (`ParseTemplate`, `DescribeTenants`); `diff` (G-290b): `src/PgProj.Semantics/TenantStandIn.cs` (the stand-in mapped to a tenant's schema), `src/PgProj.Engine/TenantDiscovery.cs` (the tenants, the shared schemas), `TenantComparison.cs` (shared and per-tenant comparison, with `LiveComparison.SetSearchPathAsync`), `TenantsComparison.cs` (the result's tenant part, its groups), the JSON in `CompareResult.cs`, and the grouped text in `src/PgProj.Cli/TenantDiffOutput.cs` (a shell's rendering); `publish` (G-290c): `src/PgProj.Engine/PublishUnit.cs` (one part's batch, `--concurrently` plan, and scripts, used by every `publish`), `PgProjEngine.PublishTenants.cs` (the parts, their checks, the run, a failure's report; the CLI prints it); `init` (G-290d): `src/PgProj.Parser/TenantSchemaRewriter.cs` (a tenant's SQL as template SQL, and the stand-in mapped back in a `search_path` setting), `src/PgProj.Engine/InitTenants.cs` (the choice, the template files, the CSV, the differing tenants), `InitReport` (the Tenants section); scripts (G-290e): `src/PgProj.Core/ScriptIncludeExpander.cs` (`ScriptPart`, the files and their `run when=` markers), `src/PgProj.Parser/ScriptVariables.cs` (psql's variables), `src/PgProj.Engine/DeployScripts.cs` (what runs for a part, a tenant's values, `build`'s checks) |
| Unread-clause check (G-227) | `src/PgProj.Parser/ClauseCoverage.cs` (generated tables), `ClauseCoverageTests` |
| Later `ALTER` forms folded onto their object | `src/PgProj.Parser/AlterTableColumnApplier.cs` (+ `.Forms.cs`), `AlterDomainCheckApplier.cs`, `AlterPublicationApplier.cs`; inheritance and partitions: `src/PgProj.Semantics/TableInheritancePass.cs`, `InheritedColumnDefaultPass.cs`, `PartitionColumnInheritancePass.cs` |
| Differential QA harness | `tools/diffqa` (`run.sh`, `runall.sh`, `triage.py`; `work/` is ignored); the real-world sweep over other projects' schemas, `tools/diffqa/realworld` (`fetch.sh` pins and checks the downloads, `rw.sh`, `runall.sh`, `history.sh` the schema-history replay over existing databases (G-418), README); publishing under write load and with failures injected, `tools/diffqa/faults` (G-420: `run.sh`, `faults.py` the checks, `proxy.py` the faults, `v1` and `v2` the project, README) |
| Mutation testing (G-421) | `tools/mutation` (`run.sh`; `diff.json`, `deploy.json`, `semantics.json`: the project mutated and the unit test projects that reach it); Stryker.NET is the local tool in `dotnet-tools.json`; `.github/workflows/mutation.yml` runs it by hand; `DEVELOPING.md` §7 says how survivors are triaged |
| The CLI, the reference shell (`docs/shells.md` walks through it) | `src/PgProj.Cli`: `Program.cs`; `BuildCommand.cs`, `DiffCommand.cs`, `PublishCommand.cs`, `InitCommand.cs`, `DocumentCommand.cs`, `AboutCommand.cs` (options, help, the engine request, the result printed and written, exit codes); `ConnectionSettings.cs` (the connection variables); `CliLog.cs` (verbosity, the two streams, masking) and `LogProgress.cs` (the engine's events as log lines); `DiffOutputWriter.cs`, `TenantDiffOutput.cs` (the text of a change set); `FilePlacement.cs`, `ErdFiles.cs`, `ErdOptions.cs`, `Documentation/DocumentationFiles.cs` (where generated files go, and what happens to one already there); `HelpLayout.cs`; `InstallKind.cs` (how this copy was installed, for `about`, G-332); `CliContext.cs` (the diagnostics' text form, displayed paths, and `pgproj.json` read alone for `document`). Transactional execution, the checks and the run of `publish`, and what `init` and `document` make are the engine's (the Engine row) |
| Live catalog reading and snapshot | `src/PgProj.Core/LiveDatabaseModelLoader.cs` (+ `.Scaffold.cs`, `.Dependencies.cs`, `.Grants.cs`, `.Unparseable.cs`); `LiveReadSearchPath.cs`; `LiveReadLockTimeout.cs` (the read's `lock_timeout`, and the tables a read gave up on, G-399) |
| Server-side rendering for comparison | `src/PgProj.Core/RolledBackRendering.cs`, `Server*Renderer.cs`, `RenderingTransaction.cs` (the lock timeout, G-358), `RenderingLockWaits.cs` (what gave up for a lock); `ServerCollationSourceResolver.cs` (a collation made `FROM` one the project does not declare, resolved through the server, G-397); `ServerFeatureRequirements.cs` |
| Project file, scripts | `src/PgProj.Core/PgProjectLoader.cs`, `PgProject.cs`, `ScriptIncludeExpander.cs`; every read goes through `FileSources/IProjectFileSource` (`DiskFileSource`, `InMemoryFileSource`, `OverlayFileSource`), and `ProjectSettings.cs` is `pgproj.json` as an object (G-309a) |
| Engine (G-309) | `src/PgProj.Engine`: `PgProjEngine.cs` (`BuildAsync`), `PgProjEngine.CheckDocument.cs` (`CheckDocumentAsync`, G-313), `PgProjEngine.Compare.cs` (`CompareAsync`), `CompareRequest`/`CompareResult` (and its JSON)/`TenantsComparison`, `LiveComparison.cs` (the live read, the server renderings, the diff), `SourceProject.cs` (source mode in memory), `TenantDiscovery`/`TenantComparison`, `ConnectionStringCheck`, `PlpgsqlBodyNotes`, `DiffPropertyLabels`, `ChangeListText`, `PgProjEngine.Publish.cs`/`PgProjEngine.PublishTenants.cs` (`PublishAsync`: the plan, the checks in the order `publish` makes them, the run), `PublishRequest`/`PublishResult` (`PublishPart`, `PublishNotice`, `PublishExecution`), `PublishUnit.cs`, `ScriptComposition.cs` (the dependency graph, the batch, the script text, the unsupported and destructive checks), `ScriptExecution.cs` (the transaction, the `--concurrently` statements, a failed statement's report), `PublishTexts.cs` (the words of the warnings and refusals), `LockWarnings.cs`, `LockCapacity.cs`, `PublicGrants.cs` (G-337), `RenderingLockNotes.cs` (G-358), `SuperuserStatements.cs` (G-265), `DeployScripts.cs`, `BuildRequest`/`BuildResult`/`EngineDiagnostic`/`EngineEvent`, `ProjectSnapshot.cs` (the run's one read of the files), `ProjectModelBuilder.cs` (parse, the files in parallel with `ParseAll`, G-312, through a `ParseCache` when the request has one, `ParseCache.cs`, G-311; semantic passes; the extra diagnostics), `DeployScriptCheck.cs`, `ErdDiagram.cs`/`ErdFilter.cs`, `DiagnosticGrouping.cs`, `EnvelopeJson.cs` (G-309f), `EngineMasking.cs` (every message the engine returns or reports, masked, never the deployment SQL, G-318), `PgProjEngine.Scaffold.cs` (`ScaffoldAsync`; `ScaffoldRequest`/`InitResult`), `InitProjectFile.cs` (the `pgproj.json` `init` writes, the password masked, the kinds it cannot read), `InitTenants.cs` and `InitReport.cs`, `PgProjEngine.Document.cs` (`DocumentAsync`), `PgProjEngine.About.cs` (`AboutAsync`, G-332), `Documentation/` (the dictionary, its tags, and its HTML, Markdown, and JSON); `src/PgProj.Engine.Tests/PublicApi.txt` is the guarded public surface; `tools/engine-parity/parity.sh` compares the CLI's output with the baseline binary; `docs/library.md` is how a program calls the engine, and `LibraryExamplesTests` runs its examples; `docs/shells.md` is how a front end is put over it |
| Test helpers for the Docker suite | `src/PgProj.Integration.Tests/EndToEndSupport.cs`, `PostgresContainerFixture.cs` |
| Schema mutation fuzzer (G-419) | `src/PgProj.Integration.Tests/Fuzz/`: `SchemaMutator.cs` (the edits, made at the places PgQuery's parse tree and PostgreSQL's lexer give, `FuzzSql.cs`, `FuzzShapes.cs`), `FuzzRunner.cs` (a case's publishes, diffs, and dump comparison), `SchemaFuzzEndToEndTests.cs` (the cases, the settings, shrinking, the report), `Corpus/` (the project it edits by default); `SchemaMutatorTests.cs` |
| Packaging (G-81, G-319, G-323) | `src/Identity.props` (who makes pgproj, MinVer; the CLI and the engine share it); `.github/workflows/release.yml`; `packaging/` (Linux, Windows, macOS builds and checks); `packaging/nuget/` (`verify-package.sh` and the `consumer` project it builds against a packed `PgProj.Engine`; `verify-tool.sh`, which installs the packed .NET tool and smoke-tests it); the engine's packing in `src/PgProj.Engine/PgProj.Engine.csproj` with `buildTransitive/PgProj.Engine.targets` (`PGPROJ001`) and the package `README.md`; `PackageRuntimesTests` |
| Sample projects | `samples/MultiSchema` (a hand-written project over several schemas); `samples/SchemaPerTenant` (the schema-per-tenant storefront, G-290f; built by `SchemaPerTenantSampleTests`, published by `SchemaPerTenantSampleEndToEndTests`) |

---

# End of Copilot Architecture Instructions
