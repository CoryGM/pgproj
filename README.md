# Hidden Key Model and Schema Tool (hkmast)

**Your PostgreSQL schema as plain SQL files in source control: checked, compared with a live database, and deployed.** hkmast does for PostgreSQL what
SQL Server Data Tools (SSDT) does for SQL Server: you write the schema as it should be, and hkmast works out the `CREATE`, `ALTER`, and `DROP`
statements that bring a database there.

- **No migration files.** Tables, views, functions, types, grants, and the rest live in ordinary `.sql` files, as you would write them by hand. To change
  the schema, change the files.
- **Checked like code.** `hkmast build` parses every file with PostgreSQL's own parser and checks the references between objects, reporting problems as
  `file:line:column` so your editor jumps to them.
- **A script you can read.** `hkmast diff` lists what differs from a database; `hkmast publish` writes the script, in dependency order, and runs it in one
  transaction when you ask.
- **Careful by default.** A change that would lose data is refused unless you allow it, changes that lock or rewrite a large table are named before
  anything runs, and objects in the way of a change (a view on a retyped column) are dropped and recreated around it.
- **Start from what you have.** `hkmast init` turns an existing database into a project, one file per object; `hkmast document` writes a data dictionary
  and diagram from your comments.

It works with PostgreSQL 14, 15, 16, 17, and 18, runs on Windows, Linux, and macOS, and is also a .NET library, `Hkmast.Engine`, for building it into
your own tools. Choosing between hkmast, EF Core migrations, Flyway, Atlas, pgCodeKeeper, or pgschema? [Why hkmast?](docs/why-hkmast.md) compares them and
says which fits which situation.

**No warranty.** hkmast changes database schemas, and a publish can drop objects and the data in them. It is provided "as is", without warranty of
any kind, and its authors accept no liability for any loss, including lost data ([Apache License 2.0](LICENSE), sections 7 and 8). Review a script
with `--dry-run` before you run it, try changes on a copy first, and keep backups.

## Contents

- [Installing](#installing)
- [A first project in five minutes](#a-first-project-in-five-minutes)
- [What the output looks like](#what-the-output-looks-like)
- [Three ways to use it](#three-ways-to-use-it)
- [Connections](#connections)
- [The project file](#the-project-file)
- [Commands](#commands)
- [Using hkmast as a library](#using-hkmast-as-a-library)
- [Learn more](#learn-more)

## Installing

The builds are self-contained: **no .NET installation is needed** to run them. They carry .NET 11, which needs an x86-64-v2 processor on x64 (one with
SSE4.2 and POPCNT) and, on Windows on Arm, one with LSE. If you have .NET 10 or 11, the .NET tool is the quickest way.

**Debian, Ubuntu, Fedora, RHEL:** install from hkmast's signed package repositories, so updates come with the system's own (amd64/x86_64 and
arm64/aarch64; [all the details](https://packages.hiddenkeyadventures.com/)):

```sh
# Debian, Ubuntu
sudo install -d -m 0755 /etc/apt/keyrings
curl -fsSL https://packages.hiddenkeyadventures.com/hkmast.asc | sudo tee /etc/apt/keyrings/hkmast.asc >/dev/null
echo "deb [signed-by=/etc/apt/keyrings/hkmast.asc] https://packages.hiddenkeyadventures.com/apt stable main" | sudo tee /etc/apt/sources.list.d/hkmast.list
sudo apt update && sudo apt install hkmast

# Fedora, RHEL
sudo curl -fsSL -o /etc/yum.repos.d/hkmast.repo https://packages.hiddenkeyadventures.com/hkmast.repo
sudo dnf install hkmast
```

**Coming from pgproj?** It is this tool's name before 0.6.0: see [Moving from pgproj to hkmast](docs/notes/renamed-from-pgproj.md).

Installed before 0.5.1? Your system still uses the old address, `corygm.github.io/pgproj`, which no longer works.
[Switch it to the new one](docs/troubleshooting.md#the-apt-and-dnf-repositories-have-a-new-address).

**With .NET 10 or 11** (any of the platforms below): install the [.NET tool](https://www.nuget.org/packages/hkmast) from nuget.org, and update it with
`dotnet tool update --global hkmast`. Unlike the other builds it needs the .NET 10 or .NET 11 runtime installed.

```sh
dotnet tool install --global hkmast
```

**Everything else**, and the same packages as files: the [releases page](https://github.com/HiddenKeyAdventures/hkmast/releases).

| Platform | Download | Install |
|---|---|---|
| Windows (x64, Arm64) | `hkmast-<version>-win-x64.msi` | Run the installer; it puts `hkmast` on the PATH. |
| Windows, portable | `hkmast-<version>-win-x64.zip` | Unpack it and run `hkmast.exe` from the folder. |
| Debian, Ubuntu | `hkmast_<version>_amd64.deb` | `sudo apt install ./hkmast_<version>_amd64.deb` |
| Fedora, RHEL, SUSE | `hkmast-<version>-1.x86_64.rpm` | `sudo dnf install ./hkmast-<version>-1.x86_64.rpm` |
| Any Linux | `hkmast-<version>-linux-x64.tar.gz` | Unpack it and run `hkmast` from the folder. |
| macOS (Apple silicon) | `hkmast-<version>-osx-arm64.tar.gz` | Unpack it and run `hkmast` from the folder (see the note below). |

Arm64 files are named the same way (`win-arm64`, `_arm64.deb`, `.aarch64.rpm`, `linux-arm64`). Then check it works:

```sh
hkmast --version
```

- **Windows:** releases after 0.2.0 are signed (publisher Cory Maass); 0.2.0 and earlier are not. SmartScreen may still warn the first time, while
  the signature is new to it; choose **More info**, then **Run anyway**.
- **macOS:** the build is not notarized, so macOS blocks the files of a browser download: `hkmast` and the SQL parser library it loads,
  `runtimes/osx-arm64/native/libpg_query.dylib`. After unpacking, clear the flag once on the whole folder, not only on `hkmast` (`-r` reaches the
  library): `xattr -dr com.apple.quarantine hkmast-<version>-osx-arm64`. Intel Macs are not supported.
- **Linux:** hkmast needs OpenSSL and ICU (`libicu`), and uses Kerberos (`libgssapi-krb5`) when it is there; the `.deb` and `.rpm` packages install
  all three. Releases after 0.2.1 work with OpenSSL 3 or 4; 0.2.1 and earlier need OpenSSL 3, so on Fedora 45 and later they cannot connect to a
  database ([troubleshooting](docs/troubleshooting.md#no-usable-version-of-libssl-was-found)).
- **Checking a download:** every release has a `SHA256SUMS.txt` (`sha256sum --check --ignore-missing SHA256SUMS.txt`), signed in
  `SHA256SUMS.txt.asc` with the [Linux signing key](packaging/linux/pgproj-signing-key.asc) (fingerprint `2154 E140 C291 AF3C 079E  B30A C954 6AE5 6857 FE31`; `gpg --import pgproj-signing-key.asc`, then
  `gpg --verify SHA256SUMS.txt.asc SHA256SUMS.txt`), build provenance (`gh attestation verify <file> --repo HiddenKeyAdventures/hkmast`; for 0.5.1 and
  earlier, `--owner CoryGM`), and a software bill of materials. The `.rpm` packages are signed with the same key; apt checks the `.deb` packages through the signed repository.

To use hkmast from .NET code instead, add the [library](#using-hkmast-as-a-library). To build it from source you need the .NET 11 SDK; see
[`DEVELOPING.md`](DEVELOPING.md).

## A first project in five minutes

You need hkmast and a PostgreSQL server you can create tables in. If you have Docker, this starts a throwaway one:

```sh
docker run --name hkmast-try -e POSTGRES_PASSWORD=secret -p 5433:5432 -d postgres:18
```

**1. Write the project.** A project is an `hkmast.json` file and a folder of SQL files. Make a folder with these three files:

`hkmast.json`

```json
{
  "name": "shop",
  "version": "1.0",
  "source": "./sql"
}
```

`sql/customer.sql`

```sql
CREATE TABLE customer (
    id    bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    email text NOT NULL UNIQUE,
    name  text NOT NULL
);
```

`sql/orders.sql`

```sql
CREATE TABLE orders (
    id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    customer_id bigint NOT NULL REFERENCES customer (id),
    placed_at   timestamptz NOT NULL DEFAULT now()
);
```

**2. Check it.** Run the commands in that folder:

```sh
hkmast build
```

```text
Loaded project: shop
Source path: /home/you/shop/sql
SQL files: 2
No diagnostics.
```

**3. Point it at the database.** The target is the database hkmast compares with and changes. Set it once for the session (or pass
`--target-connection` to each command):

```sh
export HKMAST_TARGET_CONNECTION="Host=localhost;Port=5433;Database=postgres;Username=postgres;Password=secret"   # PowerShell: $env:HKMAST_TARGET_CONNECTION = "..."
```

**4. See what would change, read the script, and run it:**

```sh
hkmast diff
hkmast publish --dry-run
hkmast publish --execute
```

`diff` lists the two tables, their columns, keys, and identity sequences as added; `publish --dry-run` prints the `CREATE TABLE` and
`ALTER TABLE ... ADD CONSTRAINT` statements; `publish --execute` runs them in one transaction. Run `hkmast diff` again and it finds nothing to do.

**5. Change the schema.** Add a column and an index to `sql/customer.sql`:

```sql
CREATE TABLE customer (
    id         bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    email      text NOT NULL UNIQUE,
    name       text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX customer_name_idx ON customer (name);
```

```sh
hkmast publish --dry-run --quiet
```

```sql
BEGIN;

ALTER TABLE "public"."customer" ADD COLUMN "created_at" timestamptz NOT NULL DEFAULT now();

CREATE INDEX "customer_name_idx" ON "public"."customer" USING btree ("name");

COMMIT;
```

hkmast wrote the `ALTER` for you. `hkmast publish --execute` applies it; so does `psql -f` with the script saved by `--output`, all of it or, if a
statement fails, none of it. If you now delete the `name` column from the file, `publish --execute` refuses,
because the column's data would be lost:

```text
Publish failed: 1 operation(s) can discard data and were not executed.
  [Table] public.customer: column "name" removed
Use --output/--dry-run to review the generated script, and pass --allow-destructive to run it anyway.
```

That is the whole loop: change the files, `build`, `diff`, `publish`. Commit the project to source control, and the same files deploy to every
environment; only the target changes. When you are done, `docker rm -f hkmast-try` removes the test server.

The [samples](samples/README.md) are two complete projects to explore: an online shop over seven schemas, and a database with a schema per tenant.

## What the output looks like

- **`diff` and `publish`:** the [first project](#a-first-project-in-five-minutes) above shows both, as hkmast prints them.
- **`document`:** the data dictionary of the schema-per-tenant sample, written from its `COMMENT ON` text, as
  [Markdown](samples/SchemaPerTenant/docs/database-documentation.md) (GitHub renders it, diagram included) and as a single
  [HTML page](samples/SchemaPerTenant/docs/database-documentation.html) (download it and open it in a browser).
- **`--erd`:** the [entity relationship diagram](samples/MultiSchema/docs/erd.md) of the online shop's 25 tables, drawn from its SQL files.

## Three ways to use it

| You have | You want | Use |
|---|---|---|
| SQL files in source control | each environment to match them | [A project in source control](#1-a-project-in-source-control): `build`, `diff`, `publish` |
| a database and no files | to put its schema under source control | [Start from a database](#2-start-from-a-database-you-already-have): `init`, then as above |
| one database that is right (dev, QA) | another to match it | [Promote one database to another](#3-promote-one-database-to-another): `diff` and `publish` with a source |

The first is the normal workflow. The other two are ways in to it, and an edge case beside it.

### 1. A project in source control

The [first project](#a-first-project-in-five-minutes) above is this workflow. In a pipeline, check the project, review the script, and run it:

```sh
hkmast build
hkmast diff    --target-connection "Host=db;Database=shop_test;Username=deploy;Password=..."
hkmast publish --target-connection "Host=db;Database=shop_test;Username=deploy;Password=..." --dry-run
hkmast publish --target-connection "Host=db;Database=shop_test;Username=deploy;Password=..." --execute
```

A second `publish` with no changes proposes nothing. `diff --exit-code` exits `2` when the database differs from the project, for a drift check in CI.

### 2. Start from a database you already have

```sh
hkmast init  --source-connection "Host=localhost;Database=shop;Username=postgres;Password=secret"
hkmast build
```

`init` reads the database (the **source**) and writes `hkmast.json` and one SQL file per object, in folders by schema and kind. It records where the
project came from, as `sourceConnectionString`, and **never** names a database to deploy to: scaffolding production does not make production the target.
From here it is workflow 1; name a target for `diff` and `publish`. `init` lists the few kinds of object it cannot read
([command reference](docs/commands.md#init)).

### 3. Promote one database to another

When a database is the reference for another, use it as the desired state, in place of SQL files:

```sh
hkmast diff    --source-connection "Host=qa;Database=shop;..." --target-connection "Host=prod;Database=shop;..." --exit-code
hkmast publish --source-connection "Host=qa;Database=shop;..." --target-connection "Host=prod;Database=shop;..." --dry-run
```

The first line of output says which way it goes (`Source qa -> Target prod`), only the target is changed, and a database cannot be its own source. The full
guide, with a dev, QA, and production walk-through and a CI parity check, is [Promoting between environments](docs/notes/promoting-environments.md).

## Connections

A connection has a **direction**. The **source** is a database a command reads; the **target** is the database a command compares with and changes.

| | Commands | Option | Environment variable | `hkmast.json` |
|---|---|---|---|---|
| **Source** | `init` (required), `document`, and `build`, `diff`, `publish` in [source mode](#3-promote-one-database-to-another) | `--source-connection` | `HKMAST_SOURCE_CONNECTION` | `sourceConnectionString` |
| **Target** | `diff`, `publish` (required) | `--target-connection` | `HKMAST_TARGET_CONNECTION` | `targetConnectionString` |

- **Where a value comes from:** the option, then the environment variable, then `hkmast.json`; the first that is not blank wins. In CI, set the variables
  and keep passwords off the command line. Passwords are masked (`Password=*****`) in everything hkmast prints.
- **`init`** takes the source from the option or the variable, and writes it into the new `hkmast.json` as `sourceConnectionString`, with the password
  replaced by `<password>`. That property is a record of where the project came from; only `document --source-connection` with no value reads it.
- **`targetConnectionString`** is written by you, never by a tool.
- **A source is read only when `--source-connection` is on the command line** (`init` always reads one). The variable and the file supply its value; they
  never switch `build`, `diff`, `publish`, or `document` away from the project's SQL files. `build` never has a target.

## The project file

`init` writes `hkmast.json` for you; [`hkmast.sample.json`](hkmast.sample.json) is a starting point if you write your own. A fuller example:

```json
{
  "name": "shop",
  "version": "1.0",
  "source": "./sql",
  "schemas": ["public"],
  "predeploy": "./scripts/pre.sql",
  "postdeploy": "./scripts/post.sql"
}
```

| Property | | What it is |
|---|---|---|
| `name` | required | The project's name. |
| `version` | required | The project's version. |
| `source` | required | The folder of SQL files. Every `*.sql` file under it is read, in any subfolder, except the `Scripts` folder directly under it. |
| `schemas` | optional | The schemas the project covers. When set, `diff` and `publish` read and compare only these (and any schema the project's SQL uses), so other projects can share the database ([details](docs/notes/schema-scoping.md)). When empty or left out, the whole database is compared. |
| `targetConnectionString` | optional | The database `diff` and `publish` compare with and change, when neither `--target-connection` nor `HKMAST_TARGET_CONNECTION` is given ([Connections](#connections)). |
| `sourceConnectionString` | optional | The database `init` scaffolded the project from, with the password replaced by `<password>`. It is never a target ([Connections](#connections)). |
| `predeploy` | optional | A SQL script run before the changes, for data and anything hkmast does not model. A line `:r <path>` includes another file. |
| `postdeploy` | optional | A SQL script run after the changes, with the same `:r` includes. Keep the files it includes in the `Scripts` folder under `source`, which is never read as schema. A file that starts with `-- hkmast: run when=changed` runs only when there are changes ([details](hkmast.json.md#running-a-file-only-when-something-changed)). |
| `excludeGrants` | optional | `true` to leave object, schema, and column privileges out of the project and the comparison (default `false`). |
| `excludeRoleMemberships` | optional | `true` to leave role memberships (`GRANT role TO grantee`) out (default `false`). |
| `excludeOwners` | optional | `true` to leave owners (`ALTER ... OWNER TO`) out; the database's owners are then not read either (default `false`). |
| `searchPath` | optional | The schemas an unqualified name is looked up in, in order, like PostgreSQL's `search_path` (default `["public"]`). |
| `tenants` | optional | For a database with a schema per tenant: a template every tenant's schema holds, the prefix of the tenants' schema names, where the list of tenants comes from, and scripts run for each tenant ([Schema-per-tenant databases](docs/notes/tenants.md), and the [`SchemaPerTenant` sample](samples/SchemaPerTenant/README.md)). |

Paths are relative to the folder `hkmast.json` is in. [`hkmast.json.md`](hkmast.json.md) describes every property in full.

## Commands

| Command | What it does |
|---|---|
| [`hkmast init`](docs/commands.md#init) | Scaffolds a new project from a live database: `hkmast.json` and one SQL file per object. |
| [`hkmast build`](docs/commands.md#build) | Parses and checks the project, and reports each problem with its file, line, and column. |
| [`hkmast diff`](docs/commands.md#diff) | Compares the project with a live database and lists what is added, removed, and changed. |
| [`hkmast publish`](docs/commands.md#publish) | Writes the script that brings a database up to date, and runs it in one transaction with `--execute`. |
| [`hkmast document`](docs/commands.md#document) | Writes a data dictionary and a diagram of the project or a database, as HTML, Markdown, and JSON. |
| [`hkmast about`](docs/commands.md#about) | Prints hkmast's version and environment, the project it finds, and its databases: paste it into a bug report. |

`hkmast --help` lists them, and `hkmast <command> --help` shows a command's options with examples. The [command reference](docs/commands.md) has every
option in full, including `--verbose` and `--quiet`, `--format json` for editors and CI, and `--erd`, which draws the project's tables as a diagram.

## Using hkmast as a library

Every command runs through `Hkmast.Engine`, a .NET library, and your code can call it the same way:

```sh
dotnet add package Hkmast.Engine
```

```csharp
using Hkmast.Engine;

var result = await new HkmastEngine().BuildAsync(new BuildRequest { ProjectFilePath = "hkmast.json" });
foreach (var diagnostic in result.Diagnostics)
{
    Console.WriteLine($"{diagnostic.File}:{diagnostic.Line}:{diagnostic.Column}: [{diagnostic.Severity}] {diagnostic.Message}");
}
```

`BuildAsync`, `CompareAsync`, `PublishAsync`, `ScaffoldAsync`, and `DocumentAsync` do what `build`, `diff`, `publish`, `init`, and `document` do, and return
the results as objects (statuses, diagnostics with their ranges, change sets, typed warnings and refusals, the script) instead of printing them. The
project's files can come from disk, from memory, or from an editor's unsaved buffers. The package needs .NET 10 or 11 and runs on win-x64, win-arm64,
linux-x64, linux-arm64, and osx-arm64; it is released with the command line, with the same version.

- [Using hkmast as a library](docs/library.md): referencing it, the calls, their results, the JSON document, and what is promised.
- [Adding a shell](docs/shells.md): for putting a new front end (an editor extension, a language server, a web API) over the engine.
- A program that is not .NET can run `hkmast build --format json` and `hkmast diff --format json`, which print the engine's results as JSON.

## Learn more

- [Why hkmast?](docs/why-hkmast.md): migration-based and state-based tools, hkmast side by side with EF Core migrations, Flyway, Atlas, pgCodeKeeper, and pgschema, and which fits which situation.
- [Command reference](docs/commands.md): every command and option.
- [CI/CD](docs/ci.md): checking every pull request, catching drift, and deploying with a review, with GitHub Actions workflows to copy.
- [Troubleshooting](docs/troubleshooting.md): what a message means and what to do about it.
- [The project file](hkmast.json.md): every property of `hkmast.json`, and how each command reads it.
- [Notes](docs/notes/README.md): how hkmast treats each part of a schema (what it models, how it compares and deploys it, and its limits), from
  [supported objects](docs/notes/supported-objects.md) and [PostgreSQL versions](docs/notes/postgresql-versions.md) to
  [destructive changes](docs/notes/destructive-changes.md), [locks on large tables](docs/notes/locks.md), and
  [renaming a column](docs/renaming-columns.md).
- [Documenting a database](documentation.md): `hkmast document` and the `@tag` lines in comments.
- [Samples](samples/README.md): complete projects to build and publish.
- [Changelog](CHANGELOG.md): what each release contains.

## Contributing and license

hkmast is licensed under the [Apache License, Version 2.0](LICENSE); see also [`NOTICE`](NOTICE) and
[`THIRD-PARTY-NOTICES.txt`](THIRD-PARTY-NOTICES.txt). hkmast is not accepting contributions yet: pull requests from outside the project are
closed without review. [`CONTRIBUTING.md`](CONTRIBUTING.md) and [`DEVELOPING.md`](DEVELOPING.md) describe how contributions will work once they
are, including the [Contributor License Agreement](CLA.md) every contributor signs.

Found a bug? Open an [issue](https://github.com/HiddenKeyAdventures/hkmast/issues/new/choose) with the output of `hkmast about`. A question or an idea goes in
[Discussions](https://github.com/HiddenKeyAdventures/hkmast/discussions). A security problem is reported privately: see [`SECURITY.md`](SECURITY.md).
