# Using hkmast as a library

Everything `hkmast` does is in a .NET library, `Hkmast.Engine`. The command line is one program that calls it; an editor extension, a language server, or a web
service can call it the same way and get the same results, as objects, without parsing printed text. This page says how.

The engine never writes to the console or to a file, never parses a command line, and returns no exit code. It reads a project, runs the pipeline, and returns a
result: what `build`, `diff`, `publish`, `init`, and `document` would print or write is data in that result, and the caller decides what to show and where to put
it. Problems a user can cause (a missing project, a project with errors, a refused publish, a database that cannot be reached) are a `Status` on the result,
never an exception; an exception means a defect in hkmast, or a cancelled run.

To put a new front end over the engine (an editor extension, a language server, a web API), read [Adding a shell](shells.md) after this page.

Every C# example on this page is compiled and run by a test (`LibraryExamplesTests` in `src/Hkmast.Engine.Tests`), which fails if the page and the code part
ways.

## Referencing it

The engine is the NuGet package `Hkmast.Engine` on nuget.org, published with every release (before 0.6.0 it was `PgProj.Engine`), with the same version as the command line. It needs .NET 10 or 11:

```sh
dotnet add package Hkmast.Engine
```

The package holds the engine and the assemblies it is built on (Core, Parser, Semantics, Dependencies, Diff, Deploy; only the engine's API is promised, see
[What is promised](#what-is-promised)), and PostgreSQL's parser, `libpg_query`, for the platforms it is built for: **win-x64, win-arm64, linux-x64,
linux-arm64 (glibc), and osx-arm64**. A build for no runtime in particular carries all five and runs on any of them; a `dotnet publish -r <rid>` keeps that
runtime's. A build or publish for any other runtime (an Intel Mac, 32-bit Windows, a musl Linux such as Alpine) fails with error `HKMAST001`, rather than when
the program first parses. Its symbols are on nuget.org's symbol server, with Source Link to this repository.

To use code that is not released yet, clone the repository and add a project reference instead:

```xml
<ItemGroup>
  <ProjectReference Include="..\pgproj\src\Hkmast.Engine\Hkmast.Engine.csproj" />
</ItemGroup>
```

The engine's references to its own projects are private (they are packed inside its package), so reference the ones whose types your code names, such as
`src/Hkmast.Core/Hkmast.Core.csproj` for the file sources, beside it.

The examples use these namespaces:

```text
using Hkmast.Core;     // the file sources, ProjectSettings
using Hkmast.Engine;   // HkmastEngine, the requests and the results
```

## Building a project

`BuildAsync` is what `hkmast build` does: read the project, parse every SQL file with PostgreSQL's own parser, build the model, and report what is wrong.

```csharp
var engine = new HkmastEngine();
var result = await engine.BuildAsync(new BuildRequest { ProjectFilePath = projectFile }, cancellationToken);

if (result.Status is BuildStatus.ProjectNotFound or BuildStatus.ProjectInvalid)
{
    Console.WriteLine(result.Message);
}

foreach (var diagnostic in result.Diagnostics)
{
    Console.WriteLine($"{diagnostic.File}:{diagnostic.Line}:{diagnostic.Column}-{diagnostic.EndLine}:{diagnostic.EndColumn}: [{diagnostic.Severity}] {diagnostic.Message}");
}
```

`HkmastEngine` holds no state between calls and may be called from several threads at once; one instance can serve a whole program. A call parses the
project's files in parallel, up to one per processor, each on a thread of its own; the results are in the files' order, as a parse of one file after another
gives them.

A `BuildResult` has the `Status` (`Succeeded`, `Failed` when the model has errors, `ProjectNotFound`, `ProjectInvalid`, and for a database, below, `Refused`,
`ConnectionFailed`, and `Locked`), a `Message` when the project could not be read, the project's name and source folder, the `Documents` read (each path with its version,
below), the `Diagnostics`, the counts by severity, and the `Model` (the semantic model, in memory; it is large and not a promised shape, so it is never in the
JSON).

**A diagnostic's place.** `File` is a full path. `Line` and `Column` are where the problem starts and `EndLine` and `EndColumn` where it ends, all 1-based and
counted in characters; the end is just past the last character, as an editor's range has it, so a one-character problem at 3:30 ends at 3:31. Any of them can
be null: a problem about the whole project (how many objects state no owner) has no place, and one with a start but no known end has no end. A problem found once
the project is read (a missing table, a duplicate, a cycle) is placed at the name or statement it is about.

## Where the files come from

The engine reads a project's files only through `IProjectFileSource`, so the caller decides where they are. Three sources come with it, all in `Hkmast.Core`.
Paths are always full paths in the source's own space.

**From disk** (`DiskFileSource`, the default): what the command line uses. Nothing to set up; the `BuildRequest` above read from disk.

**From memory** (`InMemoryFileSource`): for a web service that receives a project in a request, or a test. The paths are whatever rooted paths you choose.

```csharp
var files = new InMemoryFileSource()
    .Set("/project/hkmast.json", """{ "name": "shop", "version": "1.0", "source": "./sql" }""")
    .Set("/project/sql/customer.sql", "CREATE TABLE customer (id bigint PRIMARY KEY, email text NOT NULL);");

var fromMemory = await new HkmastEngine().BuildAsync(new BuildRequest { Files = files, ProjectFilePath = "/project/hkmast.json" }, cancellationToken);
```

A caller with no `hkmast.json` can pass its properties as `ProjectSettings`, with the folder its relative paths are resolved against. They are checked exactly
as the file is, with the same messages:

```csharp
var settings = new ProjectSettings { Name = "shop", Version = "1.0", Source = "./sql" };
var fromSettings = await new HkmastEngine().BuildAsync(new BuildRequest { Files = files, Settings = settings, RootDirectory = "/project" }, cancellationToken);
```

**Unsaved buffers over disk** (`OverlayFileSource`): for an editor. Open documents are laid over the files on disk; a buffer replaces the file of its path, and a
buffer for a file not saved yet is found too. Give each buffer the editor's version, and the result says which version it read, so a diagnostic can be matched to
the state of the buffer it describes.

```csharp
var buffers = new OverlayFileSource(DiskFileSource.Instance);
buffers.Set(openDocumentPath, unsavedText, version: 7);

var fromBuffers = await new HkmastEngine().BuildAsync(new BuildRequest { Files = buffers, ProjectFilePath = projectFile }, cancellationToken);
var document = fromBuffers.Documents.Single(d => d.Path == Path.GetFullPath(openDocumentPath));
Console.WriteLine($"Built version {document.Version} of {document.Path}");
```

`Remove` takes a buffer away when the editor closes it, and the file on disk is seen again. A run reads every file it needs once, at its start, so a buffer
changed while it runs does not mix two states into one result.

**Building again after an edit** (`ParseCache`): keep one per open project and pass it on every build of that project, and a file whose text has not changed
since the last build is not parsed again; on a project of thousands of files, a build after an edit to one of them parses that one. The result is what a build
without the cache gives. A file is parsed again when its text changes, and every file when the first schema of `searchPath` changes (the schema an unqualified
name is created in). A build leaves the cache holding its own files, so a file that is gone is not kept; `Clear` empties it, and `Count` says how many parses it
holds. It is safe from several threads. The semantic checks still run over the whole project on every build.

```csharp
var parseCache = new ParseCache();
var request = new BuildRequest { Files = buffers, ProjectFilePath = projectFile, ParseCache = parseCache };

var first = await new HkmastEngine().BuildAsync(request, cancellationToken);
buffers.Set(openDocumentPath, editedText, version: 8);
var afterTheEdit = await new HkmastEngine().BuildAsync(request, cancellationToken);
Console.WriteLine($"{parseCache.Count} files' parses held");
```

**Checking one document as it is typed** (`CheckDocumentAsync`): the diagnostics of one file without a whole build, in milliseconds on a project of any size,
since only `hkmast.json` and the deploy scripts are read. A schema or template file gets the parser's diagnostics a build gives for it (syntax errors with
their ranges, statements and clauses hkmast does not model, a statement too deep, a near-miss `@renamed-from`), parsed as the build parses it; a deploy script
or a file it includes gets the build's check of it. A missing table, a duplicate, or a cycle needs the whole project and comes only from `BuildAsync`, so keep
the two sets apart and replace each when its own kind arrives. `Kind` says what the file is to the project (`Schema`, `TenantTemplate`, `DeployScript`), and a
file the project does not read is `NotInProject`. With the project's `ParseCache` the check's parse is held, and the build that follows does not parse that
text again. The include list of a deploy script is the one on disk (or in the file source): a `:r` line added in the buffer is followed by the next build.

```csharp
var check = await new HkmastEngine().CheckDocumentAsync(
    new DocumentCheckRequest { Files = buffers, ProjectFilePath = projectFile, DocumentPath = openDocumentPath, Text = typedText, Version = 9, ParseCache = parseCache },
    cancellationToken);
if (check.Status == DocumentCheckStatus.Succeeded)
{
    Console.WriteLine($"{check.Kind} version {check.Version}: {check.Diagnostics.Count} syntax diagnostics");
}
```

**From a database** (`BuildRequest.SourceConnectionString`): what `hkmast build --source-connection` does. The database is read in one consistent snapshot, in short read-only
transactions, and scaffolded in memory, as `hkmast init` would write it, and that is built in place of the project's files, so the model and the diagnostics describe the database
and say whether what `init` writes builds. Nothing is written. The files are named `source:/...`, and `Source` says which database was read. A project, when the
request names one, still supplies `schemas`, `searchPath`, and the `exclude*` settings; it is optional, and a project with tenants is `Refused`, as is a malformed
connection string. A server that cannot be reached is `ConnectionFailed`, and so is a source that changed while it was read (its `Message` says to run it again, [Reading the database](notes/locks.md#a-source-that-changes-while-it-is-read)); a read that waited out its lock timeout behind a table another session holds is `Locked`, its `Message` naming the
table ([Reading the database](notes/locks.md#reading-the-database)). A build never connects to a target.

```csharp
var fromDatabase = await new HkmastEngine().BuildAsync(new BuildRequest { SourceConnectionString = connectionString }, cancellationToken);

if (fromDatabase.Status is BuildStatus.Refused or BuildStatus.ConnectionFailed or BuildStatus.Locked)
{
    Console.WriteLine($"{fromDatabase.Status}: {fromDatabase.Message}");
}
else
{
    Console.WriteLine($"{fromDatabase.Source}: {fromDatabase.Documents.Count} files, {fromDatabase.ErrorCount} errors");
}
```

## Comparing with a database

`CompareAsync` is what `hkmast diff` does. The request names the target's connection string as you resolved it (the command line takes `--target-connection`,
then `HKMAST_TARGET_CONNECTION`); when it is null, the project's `targetConnectionString` is used.

```csharp
var comparison = await new HkmastEngine().CompareAsync(
    new CompareRequest { ProjectFilePath = projectFile, TargetConnectionString = connectionString },
    cancellationToken);

if (comparison.Status == CompareStatus.Succeeded)
{
    Console.WriteLine($"{comparison.AddedCount} added, {comparison.RemovedCount} removed, {comparison.ModifiedCount} modified");
    foreach (var change in comparison.Changes.Modified)
    {
        Console.WriteLine($"~ {change.NodeId}");
    }
}
else
{
    Console.WriteLine($"{comparison.Status}: {comparison.Message}");
}
```

A `CompareResult` has the build part (as a `BuildResult` has it), then the change set (`Changes`: `Added`, `Removed`, `Modified`, each change with the
properties that differ), the counts, the notes about PL/pgSQL bodies, the schemas a publish would leave behind, and for a project with tenants the tenants'
side (`Tenants`). Its statuses add `Refused` (no target, a malformed connection string, the source being the target, ...), `ConnectionFailed`, and `Locked` (a table another
session held past `LockTimeout` while a database was read).
`SourceConnectionString` makes a live database the desired state in place of the project's files, as `--source-connection` does.

`AfterBuild` is a hook called once the project is built and before any database is touched, with the build part: the command line prints its header and
diagnostics there, so they appear before a slow live read.

## Publishing

`PublishAsync` is what `hkmast publish` does, in one of two modes. `PublishMode.Plan` (the default) builds, compares, writes the script, and runs every check,
and changes nothing: what `--dry-run` and `--output` do. `PublishMode.Execute` does the same and then runs the script, as `--execute` does.

`PublishResult.Script`, and each part's `Script`, is the script as `hkmast publish` prints and writes it: each transaction between `BEGIN;` and `COMMIT;`,
so it can be run as it is (`psql -f`). A program that runs a part in a transaction it opens itself uses the part's `TransactionalScript`, which has no
`BEGIN` or `COMMIT`, and then its `AfterCommit` steps, outside a transaction, one at a time.

```csharp
var engine = new HkmastEngine();
var plan = await engine.PublishAsync(
    new PublishRequest { ProjectFilePath = projectFile, TargetConnectionString = connectionString, Mode = PublishMode.Plan },
    cancellationToken);

if (plan.Status == PublishStatus.Planned)
{
    Console.WriteLine(plan.Script);
    foreach (var warning in plan.Warnings)
    {
        Console.WriteLine($"{warning.Kind}: {warning.Text}");
    }
}

// Later, once someone has read the script:
var run = await engine.PublishAsync(
    new PublishRequest { ProjectFilePath = projectFile, TargetConnectionString = connectionString, Mode = PublishMode.Execute },
    cancellationToken);

if (run.Status != PublishStatus.Published)
{
    Console.WriteLine($"{run.Status}: {run.Message}");
    foreach (var refusal in run.Refusals)
    {
        Console.WriteLine(refusal.Text);
    }
}
```

**`Execute` plans again.** It does not run the script an earlier `Plan` returned: it compares the database again on its own connection and runs what it planned
then. A script is never run against a database that changed after it was shown; if the database changed, what runs is what the project needs now, which can
differ from what was shown.

**Consents.** What the command line asks an option for, the request asks a property for, and without it `Execute` refuses before anything runs:
`AllowDestructive` (a change that can lose data or access), `AllowSuperuserStatements`, `AllowLockLimit`. `CommentsOnly`, `Concurrently`, `LockTimeout`, and
`Tenants` are the other options of `publish`.

**Variables.** `Variables` holds the values of the deploy scripts' variables (`:'name'`, `:"name"`), by name; the CLI reads them from `HKMAST_VAR_<name>`, and
a program passes its own (from a secret store, say). Only `Execute` fills them in, in what it sends: the `Script`, each part's scripts, the events, and the
messages keep the placeholders, and a value the server quotes in an error is masked as `*****`. `Execute` refuses, with a `Variables` notice, when a
variable has no value; a `Plan` warns, with the same kind, which variables a kept script needs. `tenant_schema` and `tenant_id` cannot be given
([Variables in the deploy scripts](notes/variables.md)).

**Secrets of user mappings.** A foreign server's or user mapping's option may name its value with a variable too, sent when the mapping is created.
`ApplySecrets` sends the values again to mappings that exist: null (the default) for none, empty for every variable their options name, or the names to
 send ([Foreign data](notes/foreign-data.md)).

A `PublishResult` has the compare part (`Compare`), one `PublishPart` per transaction (the whole project, or the shared schemas and each tenant), the `Script` as
`publish` prints it, the `Warnings` and `Refusals` (each a `PublishNotice` with a `Kind`, such as `Destructive`, `Superuser`, `LockRewrite`, or
`MissingRole`, the objects it names as `Items`, and the `Text` the command line prints), and after `Execute`, `Execution`: the parts published, the part that
failed, the failed statement with PostgreSQL's code, message, detail, and hint, and what was not started. Its statuses are `Planned`, `Published`, `Failed`,
`ProjectNotFound`, `ProjectInvalid`, `Refused`, `ConnectionFailed`, `ExecutionFailed`, and `Locked` (nothing planned or run). `AfterPlan` is a hook called once the plan is made and before anything
runs: the command line prints the script and the warnings there.

## Scaffolding and documenting

`ScaffoldAsync` is what `hkmast init` does, and `DocumentAsync` what `hkmast document` does. Both return the files' text and write nothing.

```csharp
var scaffold = await new HkmastEngine().ScaffoldAsync(
    new ScaffoldRequest { SourceConnectionString = connectionString, ProjectFilePath = "/new/hkmast.json", Files = new InMemoryFileSource() },
    cancellationToken);

if (scaffold.Status == InitStatus.Succeeded)
{
    Console.WriteLine(scaffold.ProjectFileText);
    foreach (var file in scaffold.Files)
    {
        Console.WriteLine($"{file.RelativePath}: {file.Content.Length} characters");
    }
}
```

An `InitResult` has the SQL files (paths relative to `OutputDirectory`), the `hkmast.json` text, the tenant file and the report when asked for, the diagram,
and what could not be read. Its `Status` is `Succeeded`, `Refused`, `ConnectionFailed`, or `Locked` (a table another session held for longer than 2 seconds
while the database was read; `DocumentAsync` with `SourceConnectionString` returns `DocumentStatus.Locked` the same way). `AfterScaffold` is a hook called with the result before the report is made: the command line writes the files there and returns
where the diagram went, so the report can link to it. `Files` is where the new project is read back from once it is scaffolded (the new files are laid over it
in memory) and says whether file names differ by case.

```csharp
var documentation = await new HkmastEngine().DocumentAsync(
    new DocumentRequest { ProjectFilePath = projectFile, Formats = [DocFormat.Markdown, DocFormat.Json] },
    cancellationToken);

foreach (var file in documentation.Files)
{
    Console.WriteLine($"{file.FileName}: {file.Text.Length} characters");
}

foreach (var problem in documentation.Problems)
{
    Console.WriteLine($"{problem.Severity} on {problem.Object}: {problem.Message}");
}
```

## Describing the environment

`AboutAsync` is what `hkmast about` prints: the engine's version, the operating system and runtime, whether PostgreSQL's parser loads, the project as it is
read (not built), and the target and source databases with where each connection string came from, the server's version, and the role's privileges. Nothing
it cannot read is an error: a missing project or a database it cannot reach within `ConnectTimeout` is in the result. It changes nothing, and no password
is in the result. A shell that shows a support or diagnostics page uses it.

```csharp
var about = await new HkmastEngine().AboutAsync(
    new AboutRequest { ProjectFilePath = projectFile, TargetConnectionString = connectionString, TargetConnectionOrigin = "settings" },
    cancellationToken);

Console.WriteLine($"hkmast {about.EngineVersion} on {about.OperatingSystem} ({about.Runtime}); parser loads: {about.ParserLoaded}");
if (about.Target is { } target)
{
    Console.WriteLine(target.Status == AboutConnectionStatus.Connected
        ? $"{target.Host}: PostgreSQL {target.ServerVersion}, superuser: {target.IsSuperuser}"
        : $"{target.Host}: {target.Message}");
}
```

`Connect = false` describes each connection string without connecting. A connection the request leaves null is taken from the project's `hkmast.json`, and
its `Origin` says so.

## Progress and cancellation

Every request takes an `IProgress<EngineEvent>`. The engine reports as it goes: the project read, each file, the model built, each database connected to and
read, each step of a publish. An event has a `Kind`, a `Level` (`Detail`, `Information`, `Warning`), and usually a `Message` in the words the command line
prints (its `[verbose]` lines are these events). It is called on the thread that runs the request, in order; do not block it for long.

Every call takes a `CancellationToken`. It is checked between files while parsing and passed to every database call; a cancelled run ends with an
`OperationCanceledException` (a cancelled task), not a status.

**Passwords are masked by the engine.** Every message a result holds or an event carries is masked before it reaches you: a status's `Message`, a diagnostic's
`Message`, an event's `Message`, a `PublishNotice`'s `Text` and its items, a failed statement's report, and what `init` and `document` say. A password in
`password=...`, `PASSWORD '...'`, or `scheme://user:password@host` becomes `*****`, as the command line has always shown it. It is pattern matching on those
shapes, not a proof that no secret remains. **The deployment SQL is never masked** (`PublishResult.Script`, each part's script and steps, what `Execute` runs):
a build may put a secret into the SQL on purpose for that deployment, and masking it would change what is deployed. Show the script with that in mind.

```csharp
using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));
var progress = new Progress<EngineEvent>(e => Console.WriteLine($"[{e.Level}] {e.Kind} {e.Message ?? e.Path}"));

var withProgress = await new HkmastEngine().BuildAsync(new BuildRequest { ProjectFilePath = projectFile, Progress = progress }, cancellation.Token);
```

## The JSON document

`BuildResult.ToJson()` and `CompareResult.ToJson()` write a result as the engine's JSON document: the document `hkmast build --format json` and
`hkmast diff --format json` print, so a program in any language can read the same thing through the command line.

```csharp
var json = result.ToJson();
var forDisplay = result.ToJson(path => Path.GetRelativePath(Environment.CurrentDirectory, path));
```

Every command has the same envelope: `schemaVersion`, `status` (camelCase: `succeeded`, `projectNotFound`, ...), `message` when there is one, then the build part
(`project` with its `name`, `file`, and `sourcePath`, `documents` with their `path` and `version`, `templateDocuments` for a project with tenants, `diagnostics`
with `severity`, `message`, `file`, `line`, `column`, `endLine`, and `endColumn` when known, and `counts` of `errors`, `warnings`, and `information`). A build
of a database adds `source` (`database`, `host`, `port`). A comparison follows the build part with its own (`source` and `target` in source mode, `added`,
`removed`, `modified`, the tenant blocks, `bodyNotes`, `undroppedSchemas`, `renderingLockWaits`, `summary`), but only when it compared.
The optional function rewrites each path; the command line makes them relative to the current folder.

`schemaVersion` is 1. It changes only when a property is removed or changes meaning; a new property does not change it, so a reader should ignore properties it
does not know. Publish, scaffold, and documentation results have no JSON of their own yet (the documentation's JSON format is a file `DocumentAsync` returns).

## What is promised

The supported API is the engine's public surface: `HkmastEngine`, its requests and results and the types they carry, and `IProjectFileSource` with its three
sources and `ProjectSettings`. A test (`PublicApiTests`, against `src/Hkmast.Engine.Tests/PublicApi.txt`) fails when that surface changes, so no change is made
by accident.

- **Before 1.0** the API can change between releases, and every change is listed in [`CHANGELOG.md`](../CHANGELOG.md).
- **From 1.0** it follows semantic versioning: within a major version, members and JSON properties are only added, never removed or changed in meaning.
- **The lower projects are not promised.** Core, Parser, Semantics, Dependencies, Diff, and Deploy are public C# because the command line and the tests use them,
  and the results carry some of their types (the change set, the model). Their shapes can change in any release; read what the engine's results give you rather
  than calling into them.
