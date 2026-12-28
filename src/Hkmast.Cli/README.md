# Hidden Key Model and Schema Tool (hkmast)

Your PostgreSQL schema as plain SQL files in source control: checked, compared with a live database, and deployed. hkmast does for PostgreSQL what SQL
Server Data Tools (SSDT) does for SQL Server: you write the schema as it should be, and hkmast works out the `CREATE`, `ALTER`, and `DROP` statements that
bring a database there. Before 0.6.0 it was the tool `pgproj`:
[what to rename](https://github.com/HiddenKeyAdventures/hkmast/blob/main/docs/notes/renamed-from-pgproj.md).

```sh
dotnet tool install --global hkmast
hkmast init --source-connection "Host=localhost;Database=shop;Username=postgres"   # a project from a database you have, in this folder
hkmast build                                                                        # check every file
hkmast diff --target-connection "Host=localhost;Database=shop_test;Username=postgres"
hkmast publish --target-connection "Host=localhost;Database=shop_test;Username=postgres" --dry-run
```

- `hkmast build` parses every file with PostgreSQL's own parser and checks the references between objects, reporting problems as `file:line:column`.
- `hkmast diff` lists what differs from a database; `hkmast publish` writes the script, in dependency order, and runs it in one transaction with `--execute`.
- `hkmast init` turns an existing database into a project, one file per object; `hkmast document` writes a data dictionary and diagram.

**Platforms:** this package needs the .NET 10 or .NET 11 runtime, on win-x64, win-arm64, linux-x64, linux-arm64 (glibc), or osx-arm64, the platforms its PostgreSQL
parser (libpg_query, PostgreSQL 18's grammar) is built for. PostgreSQL servers 14 to 18. Without .NET, use the self-contained builds, the installers, or the
apt and dnf repositories ([Installing](https://github.com/HiddenKeyAdventures/hkmast#installing)).

[hkmast](https://github.com/HiddenKeyAdventures/hkmast) · [Commands](https://github.com/HiddenKeyAdventures/hkmast/blob/main/docs/commands.md) ·
[Changelog](https://github.com/HiddenKeyAdventures/hkmast/blob/main/CHANGELOG.md) · Apache-2.0
