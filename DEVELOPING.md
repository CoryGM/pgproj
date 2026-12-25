# Developing hkmast

This guide explains how to set up a development environment, understand the architecture, run tests, and work effectively within the hkmast codebase.

---

## 1. Prerequisites

You will need:

- .NET 11 SDK 11.0.100 or a later 11.0 SDK. `global.json` pins it: the newest .NET 11 SDK installed is used (`rollForward: latestFeature`), never a later major version, even
  where one is installed. The libraries and the CLI target .NET 10 and 11 (`net10.0;net11.0`, G-357), so the NuGet package and the .NET tool work on either;
  the tests and the self-contained builds are .NET 11. `dotnet run --project src/Hkmast.Cli` needs `--framework net11.0` (or `net10.0`), and so does a
  `dotnet publish` of it. Running the .NET 10 build, as `packaging/nuget/verify-package.sh` and `verify-tool.sh` do, needs the .NET 10 runtime too.  
- PostgreSQL 14, 15, 16, 17, or 18 (local or remote). These are the versions the Docker suite is run against (G-120, G-269). The parser is
  libpg_query with PostgreSQL 18's grammar (NuGet `Npgquery`, native library only), which parses every version's SQL. The PostgreSQL 18
  schema features (`NOT ENFORCED`, temporal keys, `VIRTUAL` columns, `NOT NULL ... NOT VALID`; G-121) are supported, and a project that
  uses one can only be published to a PostgreSQL 18 server.  
- Visual Studio 2022 or JetBrains Rider  
- Git  
- Optional: Docker for running PostgreSQL locally  

---

## 2. Repository Structure

The repository is organized into clearly separated subsystems:

- Hkmast.Parser — SQL parsing via PgQuery  
- Hkmast.Semantics — semantic model and binding passes  
- Hkmast.Dependencies — dependency graph analysis  
- Hkmast.Diff — diff engine comparing semantic models  
- Hkmast.Deploy — SQL generation and deployment operations  
- Hkmast.Engine — the pipeline as a library (G-309): the project's files read through `IProjectFileSource`, `HkmastEngine.BuildAsync`, `CompareAsync`, `PublishAsync`, `ScaffoldAsync`, `DocumentAsync`; no console, no command-line parsing, no exit codes, no files written  
- Hkmast.Cli — command-line interface (init, build, diff, publish, document); the reference shell over the engine (docs/shells.md)  
- src/*.Tests — unit and integration tests  
- docs/notes/ — user documentation, one page per topic (linked from README.md)  
- docs/library.md — using `Hkmast.Engine` as a library (its examples are compiled and run by `LibraryExamplesTests`)  
- docs/shells.md — adding a front end (a shell) over the engine; the CLI is the reference one  
- samples/ — example projects: `MultiSchema` (several schemas, pre/post-deploy scripts) and `SchemaPerTenant` (a schema per tenant)  
- tools/ — `test-all-versions` (the Docker suite on every supported PostgreSQL version), `diffqa` (the differential QA harness), `engine-parity` (compares the CLI's output with a baseline build, G-309), `mutation` (mutation testing with Stryker.NET, G-421), `CleanDirectories.ps1` (deletes every `bin` and `obj` folder)  
- packaging/ — the release packaging scripts (section 13)  
- docs/ai/copilot-*.md — the governance rules for AI-assisted work (binding for Copilot, and for Claude Code via CLAUDE.md)
- CLAUDE.md — entry point that makes the governance files binding for Claude Code sessions (it holds no rules of its own)

Each subsystem has strict architectural boundaries.

---

## 3. Building the Solution

Run:

dotnet build

---

## 4. Running the CLI

From the CLI output directory:

./hkmast build --project ./hkmast.json

Adjust paths as needed for your build configuration.

---

## 5. hkmast.json

This file defines:

- SQL input paths  
- PostgreSQL connection strings (the target diff and publish use, the source init scaffolded from)  
- Optional schema filters  
- Optional output paths  

Example:

{
  "name": "mydb",
  "version": "1.0",
  "schemas": ["public"],
  "source": "./schema",
  "targetConnectionString": "Host=localhost;Database=mydb;Username=postgres",
  "predeploy": "./scripts/pre.sql",
  "postdeploy": "./scripts/post.sql"
}

---

## 6. Understanding the Pipeline

hkmast is built as a layered pipeline:

### 6.1 Parser (Hkmast.Parser)
- Uses PgQuery to parse SQL into AST nodes.

### 6.2 Semantic Passes (Hkmast.Semantics)
- Bind names, types, and references.
- Build a fully bound DatabaseModel.
- Produce semantic diagnostics.

### 6.3 Dependency Graph (Hkmast.Dependencies)
- Analyze object dependencies.
- Order operations.
- Detect cycles.

### 6.4 Diff Engine (Hkmast.Diff)
- Compare two semantic models.
- Produce added/removed/modified changes.

### 6.5 Deployment (Hkmast.Deploy)
- Convert changes into SQL operations.
- Generate scripts via ScriptGenerator.

### 6.6 Engine (Hkmast.Engine)
- The pipeline as a library, and the only way the commands run it. `HkmastEngine.BuildAsync` (what `build` does), `CompareAsync` (`diff`: the live read, the server renderings, tenants, source mode in memory), `PublishAsync` (`publish`: the plan, the checks as typed `PublishNotice` warnings and refusals, and with `PublishMode.Execute` the run, in transactions, with `--concurrently`, `--comments-only`, and tenants), `ScaffoldAsync` (`init`), and `DocumentAsync` (`document`).
- A run reads the project's files once, through `IProjectFileSource` (disk, memory, or an editor's unsaved buffers over disk), into a snapshot, and returns a result record: a `Status` for every problem a user can cause, an exception only for a defect or a cancellation. It never prints, writes a file, parses a command line, or exits.
- Hooks let a shell act between steps (`AfterBuild`, `AfterPlan`, `AfterScaffold`); progress is `IProgress<EngineEvent>`; `BuildResult.ToJson` and `CompareResult.ToJson` are the JSON document `build --format json` and `diff --format json` print.
- Its public surface is guarded by `PublicApiTests` (`src/Hkmast.Engine.Tests/PublicApi.txt`): change it on purpose, with the owner's agreement and a CHANGELOG entry. How to call it: [`docs/library.md`](docs/library.md) (its examples are run by `LibraryExamplesTests`).

### 6.7 Shells: the CLI (Hkmast.Cli)
- A shell turns a person's or a program's request into an engine request, and the result into what its world shows. The CLI is the first shell and the reference: it parses the options of init, build, diff, publish, and document (`--project`, `--source-connection`, `--target-connection`, `--output`, `--execute`, `--dry-run`, ...), reads the connection variables, calls the engine, prints and writes what it returns, and maps statuses to exit codes. Its output is fixed by `tools/engine-parity/parity.sh`.
- A new shell (an editor extension, a language server, a web API) follows [`docs/shells.md`](docs/shells.md) and holds no pipeline logic.

---

## 7. Running Tests

Run:

dotnet test

Tests live under src/*.Tests.

`src/Hkmast.Integration.Tests` runs the publish/rollback/re-diff workflow against a disposable PostgreSQL
container (Testcontainers), so **Docker must be running** for `dotnet test` to pass. Without Docker those
tests fail with "Failed to connect to Docker endpoint"; the other test projects are unaffected. Run the
integration tests after any change to `LiveDatabaseModelLoader` or deployment SQL generation.

The container is `postgres:18-alpine`, the newest supported release, unless `HKMAST_TEST_POSTGRES_IMAGE` names another image. 18 is the
baseline: test counts are measured on it. The supported versions are 14, 15, 16, 17, and 18 (G-269), and a change to the live loader or to
deployment SQL must pass the whole suite on every one of them (G-120): the older ones are where what differs on them is checked (an older server
refusing a newer construct, a catalog that reads differently). When a new major version is supported, it becomes the default and the baseline.
`ServerVersionTests` fails if the server is not the major version the image names.

**Run every version with the script.** It builds, runs the unit tests once, then the integration suite per version in parallel, at most three at a
time (each starts its own container), with a timeout per version, and prints a line per version; logs go to `artifacts/test-runs/<UTC time>/`:

    tools/test-all-versions.sh                        # bash: 14 to 18
    tools/test-all-versions.sh 15 18                  # only those
    MAX_PARALLEL=2 TIMEOUT_MINUTES=45 tools/test-all-versions.sh

    tools/test-all-versions.ps1                       # PowerShell 7
    tools/test-all-versions.ps1 -Versions 15, 18 -MaxParallel 2

The runs share the built test DLLs, so do not rebuild while one is going (`NO_BUILD=1` or `-NoBuild` skips the script's own build). One version
by hand: `HKMAST_TEST_POSTGRES_IMAGE=postgres:15-alpine dotnet test src/Hkmast.Integration.Tests`. CI runs the five as a parallel matrix on every
pull request.

**A test for one version range** says so with `[PostgreSqlVersion(Minimum = 18)]` or `[PostgreSqlVersion(Maximum = 17)]`
(`src/Hkmast.Integration.Tests/PostgreSqlVersionAttribute.cs`); on any other version it is reported as skipped with the reason. The version is
read from the image tag. A test that checks different results on different versions branches on `ServerMajorAsync()` in its body instead.

**A test that diffs a live model and a project model itself** (rather than through the CLI) uses `EndToEndSupport.DiffAsPublishedAsync`, which has the
server render the project's views first, as `diff` and `publish` do; comparing raw text depends on how a version prints a view.

**Timed tests** (G-321) are in the category `Performance`: each compares two measurements taken in the same run (a size against eight times it, or one
way against another) with a wide margin, so it does not depend on the machine, and runs alone (`[DoNotParallelize]`). They guard the performance fixes of
G-310, G-311, G-313, G-314, G-315, and G-322. `dotnet test --filter "TestCategory=Performance"` runs only them; `--filter "TestCategory!=Performance"` leaves them out.

All non-trivial changes must include tests.

To find gaps rather than test a change, use the differential QA harness in [`tools/diffqa`](tools/diffqa/README.md). It loads PostgreSQL's own
regression SQL into a database, round-trips it through `init`/`publish` and through its `pg_dump`, and compares the dumps. It writes a triage
report grouping every failure and difference. The real-world sweep, which runs hkmast over the schemas of GitLab, Synapse, MusicBrainz, and other projects (fetched, not stored here), is [`tools/diffqa/realworld`](tools/diffqa/realworld/README.md). Its `history.sh` replays real schema histories (Discourse, OpenStreetMap, GitLab) to test `publish` over a database that already exists, with rows in it.

[`tools/diffqa/faults`](tools/diffqa/faults/README.md) (G-420) publishes to a database that `pgbench` is writing to, and loses the connection or the server at every
statement of a publish, in turn. It checks that the transaction is applied whole or not at all, that running the publish again finishes the work, and that writers wait
no longer than the lock timeout. Run it after a change to how a script is run, or to what `--concurrently` leaves for after the commit.

**The schema mutation fuzzer** (G-419) is part of the Docker suite (`SchemaFuzzEndToEndTests`, category `Fuzz`). Each case makes random edits to a project:
columns added, dropped, retyped, and renamed; defaults, nullability, constraints, indexes, views, and function attributes changed; statements dropped; tables
added. It publishes the edited project into an empty database and over a database made from the original, and checks that both publishes succeed, that
`diff --exit-code` is 0 after each, and that the two databases' `pg_dump --schema-only` match (each table's columns sorted, since hkmast does not compare
column order). An edit PostgreSQL itself refuses is discarded, and the log says why. Every suite run makes the same 12 cases (seed 419); a longer run selects
the test and sets its size:

    HKMAST_FUZZ_CASES=500 dotnet test src/Hkmast.Integration.Tests --filter "TestCategory=Fuzz"
    HKMAST_FUZZ_SEED=random HKMAST_FUZZ_EDITS=5 HKMAST_FUZZ_CASES=200 dotnet test src/Hkmast.Integration.Tests --filter "TestCategory=Fuzz"
    HKMAST_FUZZ_SEED=419 HKMAST_FUZZ_CASE=52 dotnet test src/Hkmast.Integration.Tests --filter "TestCategory=Fuzz"   # one case again

Add `--logger "console;verbosity=detailed"` to see a line per case. It edits the project in `src/Hkmast.Integration.Tests/Fuzz/Corpus` unless
`HKMAST_FUZZ_PROJECT` names another project's directory, such as one `init` scaffolded from a real database (the real-world sweep leaves one per schema in
`tools/diffqa/work/realworld/rw-out/<name>/init`); run that on an image with what the project needs (`HKMAST_TEST_POSTGRES_IMAGE=pgvector/pgvector:pg18`).
A failing case is shrunk to the fewest of its edits that still fail the same way, and the test fails with a report (in the test results directory, or in
`HKMAST_FUZZ_REPORT`): each case's seed, edits, and output, with its edited project and the script of the publish over the original. Each failure is a candidate
gap; a change hkmast refuses as unsupported, a limit it states, is reported under a category of its own. `--filter "TestCategory!=Fuzz"` leaves the fuzzer out.

**Mutation testing** (G-421) measures what the unit tests would notice breaking. [Stryker.NET](https://stryker-mutator.io/docs/stryker-net/introduction/), a local
dotnet tool (`dotnet tool restore` installs it from `dotnet-tools.json`), changes a project's code in small ways, one at a time (a flipped condition, a removed
statement, an emptied string), runs the unit tests that cover each change, and reports each one no test fails on: a *survivor*. It runs one project at a time,
with every unit test project that reaches it (`tools/mutation/<project>.json`); the Docker suite is left out, since it is far too slow to run once per change:

    tools/mutation/run.sh diff                                  # Hkmast.Diff: about 25 minutes on 12 cores
    tools/mutation/run.sh deploy                                # or semantics
    CONCURRENCY=4 tools/mutation/run.sh diff                    # fewer parallel test runs (default: half the cores)
    tools/mutation/run.sh diff -m '**/DiffEngine.cs{1000..9000}'  # only part of a file (character positions, not lines)

The report is `artifacts/mutation/<project>-<UTC time>/reports/mutation-report.html` (and `.json`). Each survivor is triaged: one that hides untested behaviour
gets a test (a survivor in a `Build...ModificationDetails` method is usually a change `diff` would miss, since a modification with no detail is not reported);
one that shows wrong behaviour becomes a gap; one that no test could ever notice (an *equivalent* mutant, such as a label used only in a message for an
impossible state) is marked where it is, with its reason:

    // Stryker disable once string : the label only names the step in a diagnostic

Stryker builds the mutated project into the test projects' `bin` folders and can leave a mutated assembly there (when a run is stopped, or a file is in use), so
after a run rebuild each test project before running the tests yourself: `dotnet build --no-incremental src/Hkmast.Deploy.Tests`, one project per call (a
single call refuses several, MSB1008). A method where Stryker reports a compile error for every mutant (CS0165 on a pattern variable, `if (x is not T y)`) is
dropped whole ("safe mode"), and its survivors go unseen: assign such a variable on its own line (`var y = x as T; if (y is null) ...`).

The mutator name in a `Stryker disable` comment must be one Stryker.NET knows (`Statement`, `Block`, `Boolean`, `Logical`, `Equality`, `Conditional`,
`String`, `Linq`, `NullCoalescing`, `Initializer`, `Assignment`, `Arithmetic`, `Unary`, `Update`, `Checked`, `Bitwise`, `Regex`, `Math`, `StringMethod`,
`CollectionExpression`; a negated condition is `Boolean`): with any other name Stryker prints an error and ignores the whole comment. A comment before an `if`
or a binary expression does not reach the operands inside it; put it on its own line directly before the operand it marks.

Hkmast.Diff's survivors were triaged in G-421, Hkmast.Deploy's in G-459 (98.9%; each remaining survivor is a known gap or cannot be marked without hiding
a killed mutant next to it), and Hkmast.Semantics's in G-460 (each remaining survivor is tied to a known gap, or noted in G-460's record). Semantics is too
large for one run on a desktop (about 15,500 mutants, each running about 7,000 tests): run it a few files at a time with `-m`, at `CONCURRENCY=2` when memory
is short, since a run that is stopped writes no report. The run is slow, so it is never part of a pull request: the workflow
`Mutation testing` (`.github/workflows/mutation.yml`) runs it by hand on a hosted runner, for the project chosen, and uploads the report as an artifact.

---

## 8. Debugging Tips

- Use hkmast build to validate SQL and inspect diagnostics (`--format json` for the result as the engine returns it).  
- Use hkmast diff to compare project vs live database.  
- Use hkmast publish --dry-run to preview SQL.  
- Use hkmast publish --output ./deploy.sql to save scripts.  
- Use --target-connection (or HKMAST_TARGET_CONNECTION) to override targetConnectionString in hkmast.json.

---

## 9. Adding New SQL Features

When adding support for new PostgreSQL features:

1. Extend parser mappings.  
2. Extend semantic model types.  
3. Add or update semantic passes.  
4. Update dependency extraction.  
5. Update diff logic.  
6. Update SQL generation, and in `Hkmast.Engine` whatever the feature adds to a command's run: a check before `publish` runs is a `PublishNotice` (a new
   `PublishNoticeKind` at the end of the enum) found in the engine, never in a shell, and a statement only a superuser can run goes on `SuperuserStatements`.  
7. Update `LiveDatabaseModelLoader` and its `init` scaffold output so both `diff`/`publish` (reading a live
   database) and `init` (scaffolding a new project from one) cover the feature — see `copilot-instructions.md`
   §1, "Live Database Loader / Scaffold", for the full rule and what counts as done.
8. Add tests.
9. Update documentation.

Follow the Copilot governance files to avoid breaking invariants.

---

## 10. Development Rules

To keep the system stable:

- Do not break architectural invariants.  
- Do not change public API shapes without approval; the engine's (`PublicApi.txt`) and its JSON document are guarded by tests.  
- Do not put pipeline logic in a shell (the CLI or any other): it goes in the engine, so every shell has it.  
- Do not change diff semantics.  
- Do not change SQL generation semantics.  
- Do not change CLI command or option semantics.  
- Do not change hkmast.json field names or meanings.

---

## 11. Using GitHub Copilot

Copilot may:

- Fix bugs  
- Improve readability  
- Improve documentation  
- Add tests  
- Suggest safe refactorings  

Copilot must not:

- Change architecture  
- Change semantic meaning  
- Change CLI behavior  
- Change hkmast.json semantics  

See the copilot-*.md files in `docs/ai/` for full rules. Claude Code sessions follow the same rules via `CLAUDE.md`.

---

## 12. Asking Questions

If you are unsure about:

- whether a change is safe  
- how a subsystem behaves  
- how to extend the pipeline  

please:

- Open an issue  
- Start a discussion  
- Consult the Copilot governance files  

---

## 13. Releasing (G-81)

**Platforms.** `linux-x64`, `linux-arm64`, `win-x64`, `win-arm64`, and `osx-arm64`. There is no `osx-x64`: the `Npgquery` package
that carries libpg_query has no Intel Mac library. The projects are not tied to a platform: `dotnet build` and `dotnet test` work on
Linux, Windows, and macOS, and the build output carries libpg_query for every platform under `runtimes/<rid>/native` (`Hkmast.Parser`
copies them; `PgQueryInterop` loads the one for the running platform). A `dotnet publish -r <rid>` keeps only that platform's library.

**Versions.** The version is the git tag `vX.Y.Z` (MinVer, `src/Identity.props`, which the CLI and the engine's package share, so one tag versions both). An untagged commit builds as a pre-release of the next
version, for example `0.1.0-preview.0.181`; `hkmast --version` prints it (System.CommandLine's default option on the root command;
`Hkmast.Cli.Tests/VersionOptionTests.cs` runs it, G-167). Do not set a version by hand.

**Cutting a release.**

1. Move the `## [Unreleased]` notes of `CHANGELOG.md` under a `## [X.Y.Z] - YYYY-MM-DD` heading (they become the release notes) and
   commit.
2. Tag and push: `git tag vX.Y.Z && git push origin vX.Y.Z`. A tag with a suffix (`v0.2.0-rc.1`) is published as a pre-release; when `CHANGELOG.md`
   has no section for it, its notes are the `[Unreleased]` section (`packaging/release-notes.sh`), so step 1 waits for the final version.
3. The `Release` workflow (`.github/workflows/release.yml`) builds Linux, then Windows, then macOS, installs and runs every package,
   and creates the GitHub Release with the archives, `.deb`, `.rpm` (signed), `.msi`, `SHA256SUMS.txt` and its signature, the Linux signing key, and a
   CycloneDX SBOM. Then it rebuilds the signed apt and dnf repositories from the releases and publishes them to
   `packages.hiddenkeyadventures.com` and to GitHub Pages (jobs `package-site` and `repository`, below, Signing). It also packs the engine's NuGet
   package, `Hkmast.Engine` (G-319), verifies it on Linux, Windows, and macOS with a program that uses it (`packaging/nuget/verify-package.sh`), attaches the
   `.nupkg` and `.snupkg` to the release, and pushes them to nuget.org last (job `nuget-publish`), only when the repository variable `NUGET_PUBLISH` is `true`
   (set once the Trusted Publishing policy exists; without it the release is made and nuget.org is skipped). The CLI as a .NET tool, the package
   `hkmast` (G-323), goes the same way beside it: packed, installed with `dotnet tool install` and smoke-tested on Linux, Windows, and macOS
   (`packaging/nuget/verify-tool.sh`), attached, and pushed. Running the workflow by hand (Actions, Run workflow) is a dry
   run: it builds and verifies everything, the package included, and keeps the files as workflow artifacts; nothing is published.

**The NuGet package.** One package, `Hkmast.Engine`: the engine and the six assemblies it is built on (its project references are `PrivateAssets="all"` and
packed into `lib/net10.0` and `lib/net11.0` by the `PackInnerAssemblies` target; their `.pdb` files go to the `.snupkg`), `libpg_query` for the five runtimes under
`runtimes/<rid>/native`, a dependency on Npgsql, and `buildTransitive/Hkmast.Engine.targets`, which fails a consumer's build for any other runtime
(`HKMAST001`). `PackageRuntimesTests` checks that the parser's libraries, the package's, the build check, and the package readme name the same runtimes. It is
pushed with nuget.org's **Trusted Publishing**: the policy on the `CoryGM` nuget.org account trusts `release.yml` of `CoryGM/pgproj`, and the job exchanges
GitHub's OIDC token for a one-hour key (`NuGet/login`), so no API key is stored. The package is not author-signed; nuget.org signs every package it publishes.
A project that references the engine's project (the tests, the CLI) references the inner projects it uses itself.

**The .NET tool.** `hkmast` (`dotnet tool install --global hkmast`) is `src/Hkmast.Cli` packed with `PackAsTool` (its readme is `src/Hkmast.Cli/README.md`):
framework-dependent, so it needs the .NET 10 or 11 runtime (it carries a build for each), with every assembly it uses and `libpg_query` for the five runtimes under
`tools/<net10.0|net11.0>/any/runtimes/<rid>/native` (a build without a runtime identifier keeps them all). It is pushed by the same Trusted Publishing policy, whose
scope must allow the package `hkmast` as well as `Hkmast.*`. On a platform without a library (an Intel Mac, a musl Linux) it installs, and every file
reports `Unable to load libpg_query` (`docs/troubleshooting.md`). Every public member of the engine has an XML comment, which the package carries for IntelliSense: a public member without one fails the build (CS1591 is an error in `Hkmast.Engine.csproj`).

`CI` (`.github/workflows/ci.yml`) builds and runs the unit tests on Linux, Windows, and macOS, and the Docker integration suite on
PostgreSQL 14, 15, 16, 17, and 18, for every push to `main` and every pull request.

`Mutation testing` (`.github/workflows/mutation.yml`) runs Stryker.NET over one project, chosen when it is started by hand; never on a pull request (§7).

`Prune workflow runs` (`.github/workflows/prune-runs.yml`) runs every Monday, and by hand, and keeps the 10 most recent completed runs of each workflow, deleting
the older ones with their logs and artifacts (including the files a `Release` dry run keeps). A run that is still going is not touched.

**Building the packages locally.** These are the commands the workflow runs (version without the `v`):

```sh
packaging/linux/build-packages.sh linux-x64 0.1.0 dist      # .tar.gz, .deb, .rpm (nfpm, or Docker for its image)
packaging/linux/verify-packages.sh dist 0.1.0 linux-x64     # installs each in a clean container, runs it, and connects it to a PostgreSQL it starts (Docker)
packaging/linux/signing-key.sh signing                      # the key from LINUX_SIGNING_KEY, or else a throwaway one (Docker)
packaging/linux/sign-rpms.sh dist signing                   # signs and checks the .rpm files
packaging/linux/build-repository.sh site signing stable/ testing/   # the apt and dnf repositories from two folders of packages
packaging/linux/verify-repository.sh site stable 0.1.0 linux-x64   # installs from them with apt and dnf in clean containers (or from an https:// address)
packaging/publish-unix.sh osx-arm64 0.1.0 dist              # run on a Mac: it signs ad hoc with codesign
packaging/smoke-test.sh path/to/hkmast 0.1.0                # starts hkmast and builds packaging/smoke
dotnet pack src/Hkmast.Engine/Hkmast.Engine.csproj -c Release -o nupkg
packaging/nuget/verify-package.sh nupkg 0.1.0               # the package's contents; a program using it built, published, and run
dotnet pack src/Hkmast.Cli/Hkmast.Cli.csproj -c Release -o nupkg
packaging/nuget/verify-tool.sh nupkg 0.1.0                  # the tool's contents; installed with dotnet tool install, and smoke-tested
```

```powershell
dotnet tool install --global wix --version 5.0.2
packaging/windows/build-packages.ps1 -Rid win-x64 -Version 0.1.0 -Output dist   # .zip and .msi
```

Build the Linux packages on Linux (a Windows file system loses the executable bit that the `.tar.gz` needs). They carry the .NET runtime of the SDK
that builds them, which must be a runtime with OpenSSL 4 support (.NET 10.0.15 or later, or .NET 11) to load OpenSSL 4 (Fedora 45, Ubuntu 26.10):
`verify-packages.sh` checks the archive with only OpenSSL 4 and the `.rpm` on the newest Fedora, and both fail on a runtime without it with
`No usable version of libssl was found` (G-334).

**Signing.**

- *Windows* (G-333): the workflow signs `hkmast.exe` and `Hkmast.*.dll` before they are zipped and packed into the MSI, then the MSI, with **Azure
  Artifact Signing** (account `pgprojsigning` in East US, certificate profile `pgprojrelease`, subject `CN=Cory Maass`), timestamped by
  `http://timestamp.acs.microsoft.com` (the service's certificates last about three days), and checks each with `signtool verify /pa`. Nothing secret is
  stored: the `windows` job runs in the environment `release` (Settings, Environments; it allows tags `v*` and the branch `main`, so a dry run signs
  too), whose secrets `AZURE_CLIENT_ID` and `AZURE_TENANT_ID` name an app registration with a federated credential for
  `repo:CoryGM@1860202/pgproj@1431014955:environment:release` and the Artifact Signing Certificate Profile Signer role on the profile. (The repository
  uses GitHub's immutable OIDC subject, which carries the owner's and the repository's IDs, so a recreated repository gets a new ID and the credential
  must be changed to it.) signtool's plugin
  (`Microsoft.ArtifactSigning.Client`, its version and SHA256 pinned in `release.yml`) logs in as that app with GitHub's OIDC token; Azure accepts one for
  about five minutes, so `build-packages.ps1` fetches a new one before each signing. No `az login` and no Azure subscription is involved. Without the
  secrets (a fork) the files are built unsigned. A local `build-packages.ps1` builds unsigned files.
- *macOS:* the files are ad-hoc signed only (Apple silicon will not run an unsigned executable). They are not signed with a Developer
  ID and not notarized (no Apple Developer account), so a browser download is quarantined (`README.md`, Installing).
- *Linux* (G-331): one OpenPGP key, `packaging/linux/pgproj-signing-key.asc` (the public half; the fingerprint is checked against the secret), signs the
  `.rpm` files, `SHA256SUMS.txt` (`SHA256SUMS.txt.asc`, which covers every file of a release), and the apt and dnf repositories' metadata. The `.deb` files
  are not signed themselves: apt checks the repository they come from. The job `linux-signing` signs the `.rpm` files and, with the release key, replaces
  the unsigned ones in the build's artifacts; it also builds the repositories from that build and installs from them with apt (Debian 12, Ubuntu 24.04)
  and dnf (Fedora) on amd64 and arm64. Without the secrets `LINUX_SIGNING_KEY` and `LINUX_SIGNING_PASSPHRASE` it does all of that with a throwaway key,
  and nothing is released signed or published.
  - *The repositories' address* (G-449; job `package-site`, on a tag): users are given `https://packages.hiddenkeyadventures.com`, an Azure Static Web App
    on the free plan. It serves the key, the repository files and the signed indexes, and redirects each package to its GitHub Release
    (`packaging/linux/build-redirect-site.sh`, which stops if a package is not byte for byte the released one). The job deploys with the app's deployment
    token, the secret `PACKAGE_SITE_TOKEN`, then installs from the live site with apt and dnf. To publish it without a release, from any branch: Actions,
    Release, Run workflow, tick **Only publish packages.hiddenkeyadventures.com**.
  - *The old address* (job `repository`, on a tag): GitHub Pages serves `https://corygm.github.io/pgproj` (Settings, Pages, Source: GitHub Actions; the
    `github-pages` environment allows tags `v*`). Each tag rebuilds the whole site from the GitHub Releases (`packaging/linux/collect-releases.sh`):
    `stable` holds the three newest releases, and `testing` the newest pre-release when it is newer than the newest release, or else the newest release.
    Pages serves at most 1 GB, and a version's four packages are about 170 MB. Its page and `.repo`
    files name the new address. An older `.rpm` that was released unsigned is signed as it goes in.
  - *Making the key* (once, on a trusted machine; Git for Windows includes `gpg`):

    ```sh
    gpg --quick-generate-key "hkmast release signing <1860202+CoryGM@users.noreply.github.com>" rsa4096 sign 2y
    gpg --list-secret-keys --keyid-format long                                   # the fingerprint
    gpg --armor --export <fingerprint> > packaging/linux/pgproj-signing-key.asc  # commit this
    gpg --armor --export-secret-keys <fingerprint> | gh secret set LINUX_SIGNING_KEY -R CoryGM/pgproj
    gh secret set LINUX_SIGNING_PASSPHRASE -R CoryGM/pgproj                      # asks for the passphrase
    ```

    Keep a backup of the secret key offline. Before it expires, extend it (`gpg --quick-set-expire <fingerprint> 2y`), export the public key again, and
    update both the file and the secret: users import the key again from `hkmast.asc`.

**Provenance.** The workflow attests build provenance (`gh attestation verify`) when the repository is public; the step is skipped while
it is private, because attestations for private repositories need a plan this project does not have.

**Tools.** MinVer (versions), nfpm (`.deb`, `.rpm`; container image `ghcr.io/goreleaser/nfpm`), WiX 5.0.2 (MSI), CycloneDX (SBOM), `NuGet/login` (Trusted
Publishing), GnuPG, `rpmsign` and `createrepo_c` (in a Fedora container) and `apt-ftparchive` (in a Debian one) for the Linux signing and repositories, and
`actions/upload-pages-artifact` and `actions/deploy-pages` (GitHub Pages), and the Static Web Apps CLI (`@azure/static-web-apps-cli`, pinned). WiX 6
and later make the person installing it accept a fee-related EULA (`wix eula accept`), so 5.0.2 is pinned deliberately.

---

Happy developing!