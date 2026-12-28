# Command reference

Every `hkmast` command and option, in full. For what hkmast is, how to install it, and a first project, start with the [README](../README.md);
`hkmast --help` and `hkmast <command> --help` print the same options at the terminal.

- [The commands](#commands): [`init`](#init), [`build`](#build), [`diff`](#diff), [`publish`](#publish), [`document`](#document), [`about`](#about)
- [Promoting between environments](#promoting-between-environments): the rules of `--source-connection` on `build`, `diff`, and `publish`
- [Options every command takes](#options-every-command-takes): `--help`, `--verbose` and `--quiet`, and the diagram (`--erd`)

The project file is [`hkmast.json.md`](../hkmast.json.md), connections are [Connections](../README.md#connections), and how hkmast treats each part of a
schema is in the [notes](notes/README.md).

## Commands

| Command | What it does |
|---|---|
| [`init`](#init) | Scaffolds a new project from a live database. |
| [`build`](#build) | Builds the project and reports problems. |
| [`diff`](#diff) | Compares the project with a live database. |
| [`publish`](#publish) | Writes, and optionally runs, the script that updates a database. |
| [`document`](#document) | Writes a data dictionary and diagram of the project or a database. |
| [`about`](#about) | Prints hkmast's version and environment, the project it finds, and its databases, for a bug report. |

Every command also takes `--verbose` or `--quiet` and `--help` (see [Options every command takes](#options-every-command-takes)).
`init`, `build`, `diff`, and `publish` take `--erd` to draw the project's tables ([Entity relationship diagram](#entity-relationship-diagram---erd)).

### init

Scaffolds a new project from an existing database: an `hkmast.json` and one SQL file per object.

Files go in Title Case folders under the output directory:

- `Schema/<schema>/<schema>.sql` for the schema itself, with its grants and default privileges. A privilege a role holds on every table (views and
  foreign tables included), every sequence, or every function of the schema is written here once, as `GRANT ... ON ALL TABLES|SEQUENCES|FUNCTIONS IN
  SCHEMA`, rather than in each object's file.
- `Schema/<schema>/Table/<table>.sql` for a table, with its constraints, indexes, triggers, row-level security policies, rules, extended
  statistics, and grants (but for a grant written once for the whole schema, above).
- `Schema/<schema>/ForeignTable/<table>.sql` for a foreign table, the same way ([foreign data](notes/foreign-data.md#foreign-tables)).
- `Schema/<schema>/View/`, `Function/`, `Procedure/`, `Sequence/`, `Type/`, `Collation/`, `Aggregate/`, `Operator/`,
  `TextSearchDictionary/`, and `TextSearchConfiguration/` for the other kinds in a schema. A materialized view's indexes, and a view's
  rules, are in the view's file; a type's, domain's, function's, or procedure's privileges in its own ([type privileges](notes/type-privileges.md), [routine
  privileges](notes/routine-privileges.md)).
- `Extension/`, `EventTrigger/`, `Cast/`, `Publication/`, `ForeignDataWrapper/`, and `Server/` (a server with its user mappings) at the top, for what belongs
  to no schema. An extension that requires others is
  written after them, in the file of the one that sorts last ([extensions](notes/extensions.md)).

Each object's owner is written beside it as `ALTER ... OWNER TO` (a sequence owned by a column has none; it follows its table). The
folder names are only a convention: `build`, `diff`, and `publish` read every `*.sql` file under `source`, whatever its folder is called.

Two objects whose names differ only by case, such as tables `"T"` and `t`, get files of those names (`T.sql`, `t.sql`) when the output folder's
file system tells them apart, and `t~2.sql` for the second when it doesn't. hkmast asks the file system by writing a temporary file and checking
whether the same name in the other case finds it. If it can't write there, it assumes Windows and macOS are case-insensitive and other systems
case-sensitive.

Options:

- `--source-connection <connection-string>` - the database to read (the source). Without it, the `HKMAST_SOURCE_CONNECTION` environment variable is used; one of the two is required. A table another session holds `ACCESS EXCLUSIVE` for more than 2 seconds stops `init` with an error that names it ([Reading the database](notes/locks.md#reading-the-database)).
- `--project <path>` - where to write `hkmast.json` (default `hkmast.json`).
- `--output <directory>`, `-o <directory>` - where to write the SQL files, relative to `--project`'s folder unless absolute (default
  `./sql`). It is created if it does not exist.
- `--name <name>` - the project's `name` (default: the database name from `--source-connection`).
- `--force` - overwrite an existing `hkmast.json`, or write into an output directory that is not empty. Without it, `init` refuses to.
- `--schemas <list>` - scaffold only these schemas, as a comma-separated list (`--schemas app,reporting`) or the option repeated.
  `public` is included only if it is named. A schema the database does not have is an error.
- `--exclude-schemas <list>` - scaffold every schema except these. It cannot be combined with `--schemas`. `pg_catalog` and
  `information_schema` are never scaffolded.
- `--exclude-grants`, `--exclude-role-memberships`, `--exclude-owners` - leave that category out, and set `excludeGrants`,
  `excludeRoleMemberships`, or `excludeOwners` to `true` in the new `hkmast.json`.
- `--report` - also write a Markdown report of the run (see [The report](#the-report)).
- `--tenant-prefix <prefix>` - for a database with a schema per tenant (`tenant_acme`, `tenant_globex`, ...): scaffold the shared schemas as usual,
  one tenant (the first by name, or `--tenant-from <identifier>`) into `Tenant/` as the template with its schema name taken out, name the tenants that
  differ from it, and write the `tenants` block into `hkmast.json`. `--tenant-file` also writes `tenants.csv` listing the tenants found; `--tenant-query
  <sql>` writes that query instead. See [Schema-per-tenant databases](notes/tenants.md#starting-from-a-database-init).
- `--erd [path]` and the other ERD options - also draw the tables (see [Entity relationship diagram](#entity-relationship-diagram---erd)).

Examples:

```sh
hkmast init --source-connection "Host=localhost;Database=mydb;Username=postgres;Password=postgres"
hkmast init --source-connection "Host=localhost;Database=mydb" -o ./schema --project ./db/hkmast.json
hkmast init --source-connection "Host=localhost;Database=mydb" --force
hkmast init --source-connection "Host=localhost;Database=mydb" --exclude-grants --exclude-role-memberships
hkmast init --source-connection "Host=localhost;Database=mydb" --schemas app,reporting --report --erd
hkmast init --source-connection "Host=localhost;Database=mydb" --exclude-schemas audit,staging
hkmast init --source-connection "Host=localhost;Database=mydb" --tenant-prefix tenant --tenant-file
```

**The connection string** in the new `hkmast.json` is `sourceConnectionString`: `--source-connection` as you gave it, with the password replaced by `<password>`. It records where
the project came from and is never the database `diff` and `publish` change; name that with `--target-connection` ([Connections](../README.md#connections)).

**Choosing schemas.** With `--schemas` or `--exclude-schemas`, the new `hkmast.json` lists the schemas that were scaffolded in `schemas`,
so later commands read only those; without either, `schemas` is left out. Objects in a schema that was left out are not in the
project, and references to them (a foreign key, a column type, a view's source) are kept as they are: `hkmast build` reports each one
as a warning, and the report lists them.

**What `init` prints:**

```
Wrote 7 SQL file(s) to: C:\work\shop\sql
Wrote project file: C:\work\shop\hkmast.json
Wrote report: C:\work\shop\sql\init-report-2026-10-02-14-03-11.md
Not read by hkmast, so absent from the scaffolded project even if the database has them:
  - roles and their settings (role memberships are scaffolded)
  - text search parsers and templates (a text search configuration and a dictionary are scaffolded)
  - tablespaces (a table's TABLESPACE clause is scaffolded)
  - subscriptions
  - operator classes and families
  - conversions
  - shell types with no definition (a base type is scaffolded, with its functions)
  - languages
  - transforms
  - access methods
  - security labels
  - database-level settings
  - a column's statistics target and options (ALTER COLUMN ... SET STATISTICS, SET (n_distinct = ...))
  - comments on event triggers, rules, operators, aggregates, casts, publications, and a domain's constraints (the objects themselves are scaffolded)
  - indexes PostgreSQL marks INVALID, left by a failed CREATE INDEX CONCURRENTLY (each is named)
Check for them before relying on the scaffold as complete.
Run 'hkmast build' to validate the scaffolded project.
```

The list of kinds hkmast does not read is also in `hkmast init --help`; `--quiet` leaves it out of the output. Everything else a database
can hold is scaffolded, including event triggers, casts, operators, aggregates, collations, text search dictionaries and
configurations, publications, rules, extended statistics, foreign data wrappers, servers and user mappings, and foreign tables (in `Schema/<schema>/ForeignTable/`). See [What is supported](notes/supported-objects.md). A base type is written with its shell and its support functions in its own file ([base types](notes/base-types.md)); a shell left without a definition is left out, and `init` names it. An index of a plain table that PostgreSQL marks `INVALID` (left by a failed `CREATE INDEX CONCURRENTLY`) is left out, as `pg_dump` leaves it out, and `init` names it; an index `ON ONLY` a partitioned table, invalid until its partitions' indexes are attached, is kept and written `ON ONLY`. A partition's index attached to its partitioned table's index is written with `ALTER INDEX ... ATTACH PARTITION` when nothing else would make it: one with a name of its own, and every one attached to an index written `ON ONLY` ([partitioning](notes/storage-partitioning-and-comments.md#partitioning)).

#### The report

`--report` writes `init-report-<yyyy-MM-dd-HH-mm-ss>.md` (the time `init` started, in UTC) at the root of the output directory. It is
Markdown, not SQL, so `build` ignores it. It starts with a contents list and has these sections, leaving out any that would be empty:

- **Arguments** - the options used, with the password masked.
- **Summary** - when the run started and ended and how long it took; the server, its PostgreSQL version, and the database; the schemas
  scaffolded; a link to the diagram if `--erd` was used, saying what was done with the file and why; and, per schema, the number of
  objects of each type.
- **Modeled objects** - a table per schema, by type then name, with the file each object is in. Indexes, constraints, triggers,
  policies, rules, and extended statistics are listed too; grants, owners, and comments are not (they are in their object's file).
- **Not modeled: not supported** - the kinds hkmast cannot read, and the objects of those kinds it found: in the scaffolded schemas (a
  text search parser or template, an operator class or family, a conversion, a shell type) and in the database (a language, a transform,
  an access method).
- **Not modeled: excluded** - the schemas left out and the files that refer to them, and how many grants, memberships, or owners each
  `--exclude-*` option left out. References are found by looking for `schema.` in the SQL, and PostgreSQL writes names in `public`
  without the schema, so a reference into an excluded `public` is not found.
- **Not modeled: cluster-wide** - the roles that own, or hold a privilege or membership on, a scaffolded object; the tablespaces its
  tables use; and the database's subscriptions. These belong to the whole server, so hkmast reports them and does not model them.

### build

Builds the project and prints what it finds wrong. Each problem starts with where it is, the way a compiler reports it, so editors and
terminals can link to it:

```
sql/Schema/s/Table/b.sql:3:30-3:31: [Error] syntax error at or near ","
```

That is `file:line:column-endLine:endColumn`, 1-based, counted in characters. The end is the position just after the last character, as an editor's
range has it, so the comma above (one character at column 30) ends at column 31, and an error at the end of the text, with nothing to underline, starts
and ends in the same place. A syntax error covers the token the parser stopped at; a warning about a statement hkmast does not model covers the
statement (without its closing `;`); a warning about an expression or type whose text could not be read as written runs from where it starts to the end
of its statement; a warning about a `-- @renamed-from` comment covers the comment. A problem found once the project is read (a missing table, type, or
function, a duplicate, a name off the search path, a dependency cycle) covers what it is about: the name it cannot find where that name is written (the
table after `REFERENCES`, a column's type), else the column or the statement that names it (without its `;`); a cycle is shown at its first object. Only a
problem about the project as a whole (how many objects state no owner) has no position. A place that is not a range, because the end is not known, is
`file:line:column`, `file:line`, or `file`.

The path is relative to the current directory when the file is under it. `diff` and `publish` report problems the same way.

Options:

- `--project <path>` - the project file (default `hkmast.json`).
- `--dump-model <file>` - write the model hkmast built as indented JSON, to see how it read the project.
- `--format text|json` - `text` (the default) is the header and the problems above. `json` writes the result as one JSON document on standard output, for an
  editor or CI: the start of the document `diff --format json` writes (`schemaVersion`, `status`, which is `succeeded`, `failed`, `projectNotFound`, or
  `projectInvalid`, and with `--source-connection` also `refused`, `connectionFailed`, or `locked` (a table another session holds, [Reading the database](notes/locks.md#reading-the-database)), `project`, `documents` with their versions, `diagnostics`, each with its
  `file`, `line`, `column`, `endLine`, and `endColumn` when known, `counts` by severity, and with `--source-connection` the `source` database). Everything else, the
  header and the problems' text included, goes to standard error. The exit code is the same.
- `--exclude-grants`, `--exclude-role-memberships`, `--exclude-owners` - override `excludeGrants`, `excludeRoleMemberships`, or
  `excludeOwners` for this run, either way (`--exclude-grants false` brings grants back).
- `--source-connection [<connection-string>]` - build a live database in place of the project's SQL files: it is scaffolded as `init` does, in one consistent snapshot read in
  short read-only transactions ([Reading the database](notes/locks.md#reading-the-database)), so `--dump-model` and `--erd` describe the database and the diagnostics say whether what `init` would write builds. With no value it reads `HKMAST_SOURCE_CONNECTION`; only the
  option on the command line turns the mode on. `hkmast.json` is optional and still supplies `schemas`, `searchPath`, and the `exclude*` settings; not for a project with tenants.
  `build` never connects to a target.
- `--erd [path]` and the other ERD options - also draw the tables.

Examples:

```sh
hkmast build
hkmast build --project ./hkmast.json
hkmast build --dump-model ./model.json
hkmast build --format json
hkmast build --quiet
hkmast build --verbose
hkmast build --erd
hkmast build --erd docs/model
hkmast build --source-connection "Host=localhost;Database=mydb" --dump-model ./model.json
hkmast build --erd policies --erd-schemas policies
```

### diff

Compares the project with a live database. It lists each added (`+`), removed (`-`), and changed (`~`) object, each changed property
as `old -> new`, and ends with the counts (`Added: n`, `Removed: n`, `Modified: n`). A property is named as you would write it (`Default`,
`Query`, `Owner`, `Columns changed`).

Options:

- `--project <path>` - the project file (default `hkmast.json`).
- `--target-connection <connection-string>` - the database to compare with (the target). Without it, the `HKMAST_TARGET_CONNECTION` environment variable is
  used, then `targetConnectionString` from `hkmast.json`; one of the three is required.
- `--source-connection [<connection-string>]` - use a live database as the desired state in place of the project's SQL files, to compare two databases
  ([Promoting between environments](#promoting-between-environments)). With no value it reads `HKMAST_SOURCE_CONNECTION`; only the option on the command line turns
  the mode on.
- `--format text|json` - `text` (the default) is the list above. `json` writes the comparison as one JSON document on standard output, for
  an editor or CI, the same document the engine returns (it starts as `build --format json`'s does: `schemaVersion`, `status`, `project`, `documents` with their versions, `diagnostics` (each with its `file`,
  `line`, `column`, `endLine`, and `endColumn` when known; the end is just past the last character) and `counts`, then `added`, `removed`, and `modified` (each change with its
  `property`, named as in the text, `old`, and `new`), `bodyNotes`, `undroppedSchemas`, `renderingLockWaits` (objects compared without the server's rendering, because their table stayed locked), and `summary` counts; `source` and `target` with `--source-connection`, and the tenant blocks for a project with
  tenants). Everything else goes to standard error. When nothing could be compared (the project has errors, the run is refused, a database cannot be
  reached or read for a table another session holds), the document has that `status` (`failed`, `refused`, `projectNotFound`, `connectionFailed`, `locked`, ...), a `message`, and what was read, without the
  comparison's part, and the exit code is `1`.
- `--exit-code` - exit with `2` when there are differences (an added, removed, or modified object) and `0` when there are none, for a CI
  drift check; an error is still `1`, and warnings are not differences. Without it, `diff` exits `0` whether or not it finds differences.
- `--exclude-grants`, `--exclude-role-memberships`, `--exclude-owners` - override the `hkmast.json` setting for this run; it applies to
  both the project and the database.
- `--lock-timeout <duration>` - wait at most this long for each lock taken while the server renders the project's objects to compare them
  (`5s`, `500ms`, `2min`; `0` waits as long as the server allows; `2s` when not given). `diff` changes nothing, but rendering a trigger, rule, or policy
  locks its table against every other query for that moment, as does a column the project renames while views are rendered
  ([Locks `diff` takes](notes/locks.md#locks-diff-takes)); an object whose lock is not granted in time is compared without the rendering, which can
  report a difference that is not there, and `diff` warns which (`renderingLockWaits` in `--format json`). It also bounds the read of the database:
  a table another session holds `ACCESS EXCLUSIVE` for longer stops `diff` with an error that names it
  ([Reading the database](notes/locks.md#reading-the-database)).
- `--tenants <identifiers>` - for a project with tenants, compare only these tenants (`--tenants acme,globex`; identifiers, not schema names). Such a
  project is compared in parts: the shared schemas once, then each tenant's schema against the template, the tenants grouped by the changes they need
  ([Schema-per-tenant databases](notes/tenants.md#comparing-diff)).
- `--erd [path]` and the other ERD options - also draw the tables.

Examples:

```sh
hkmast diff --project ./hkmast.json
hkmast diff --target-connection "Host=localhost;Database=mydb;Username=postgres;Password=postgres"
hkmast diff --target-connection "Host=localhost;Database=mydb" --exclude-grants
hkmast diff --target-connection "Host=localhost;Database=mydb" --format json
hkmast diff --target-connection "Host=localhost;Database=mydb" --exit-code
hkmast diff --target-connection "Host=localhost;Database=mydb" --verbose
hkmast diff --target-connection "Host=localhost;Database=mydb" --erd
hkmast diff --target-connection "Host=localhost;Database=mydb" --tenants acme,globex
```

### publish

Writes the script that brings a database up to date with the project, and runs it if you ask. The statements are in dependency order,
and an object in the way of a change (a view on a column whose type changes, say) is dropped and created again around it (see
[Dependent objects](notes/dependent-objects.md)).

- **Review first:** `--dry-run` prints the script, and `--output <file>` writes it to a file. Without `--execute`, the script is only
  printed.
- **Run it:** `--execute` runs the script in a single transaction, so a failure partway leaves nothing applied. The error gives the server's message, its
  hint and detail, and the statement that failed.
- **Changes that lose data are refused** unless you add `--allow-destructive`. See [Destructive changes](notes/destructive-changes.md).
- **Changes that rewrite or lock a table that already exists are named** before anything runs (a column type change, `SET NOT NULL`, a new
  index or constraint, ...), and `--lock-timeout 5s` makes a publish give up and roll back rather than wait behind another session's long
  transaction. See [Locks and large tables](notes/locks.md).
- **Indexes and constraints can be built without blocking writes:** with `--concurrently`, a new index on a table that already exists is
  built with `CREATE INDEX CONCURRENTLY` after the transaction commits, and a new foreign key or `CHECK` is added `NOT VALID` and validated
  after it. See [Locks and large tables](notes/locks.md#--concurrently).
- **A script that needs more locks than the server's lock table holds is refused** unless you add `--allow-lock-limit`: the transaction keeps every
  relation it changes locked until it commits, and PostgreSQL would fail partway with `out of shared memory`. See [Locks and large tables](notes/locks.md).
- **Statements only a superuser can run are refused** unless you add `--allow-superuser-statements` and connect as a superuser. See
  [Statements only a superuser can run](notes/superuser-statements.md).
- **A printed or written script carries its transaction:** it starts with `BEGIN;` and ends with `COMMIT;` (a `SET lock_timeout` from `--lock-timeout`
  comes before the `BEGIN`), so `psql -f deploy.sql` applies all of it or, when a statement fails, none of it, as `--execute` does. Do not add psql's
  `--single-transaction`. The `--concurrently` statements come after the `COMMIT`, and a project with tenants has a transaction per part: for those,
  `publish` warns and advises `psql -v ON_ERROR_STOP=1 -f deploy.sql`, so psql stops at the first error.
- **A pre- or post-deploy script runs inside that transaction,** so `build` reports, at its line, a statement that would break it: one that ends the
  transaction (`COMMIT`, `END`, `ROLLBACK`, `ABORT`, `PREPARE TRANSACTION`) and one PostgreSQL refuses inside a transaction (`VACUUM`,
  `CREATE INDEX CONCURRENTLY`, `CREATE DATABASE`, `ALTER SYSTEM`, ...) are errors, which stop `publish`; a `BEGIN` is a warning. A savepoint is fine.
- **The deploy scripts can name a value instead of writing it:** `:'name'` or `:"name"`, psql's syntax, for a password or a value per environment.
  `--execute` takes it from the environment variable `HKMAST_VAR_<name>`, only in what it runs, and refuses to run when one is not set; the value is
  never printed and is masked in an error. A printed or written script keeps the variables, and `publish` names them: run it with
  `psql -v name=value -f deploy.sql`. See [Variables in the deploy scripts](notes/variables.md).
- **A project with tenants is published in parts:** the shared changes in one transaction, then each tenant in a transaction of its own, a new tenant's
  schema created first; every part is checked before anything runs, and a failure stops the run and says what was published (see
  [Schema-per-tenant databases](notes/tenants.md#deploying-publish)).
- **A drop of something a PL/pgSQL body names is noted.** PostgreSQL records no dependency for such a body, so it does not stop a table, view, function, or qualified column that a
  routine's body uses from being dropped, renamed, or retyped, and the routine fails when it runs. `diff` and `publish` say which routine names what ([PL/pgSQL bodies](notes/plpgsql-bodies.md)).
- **A privilege given to `PUBLIC` is spelled out.** Before anything runs, a warning lists each statement that gives `PUBLIC` (every role, including roles
  created later) a privilege it does not have now, what every role can then do, and the `REVOKE` that keeps it revoked: PostgreSQL's default given back to a
  type, domain, function, procedure, or the `public` schema the database has it revoked on, because the project does not revoke it (a `SECURITY DEFINER` routine is marked); a
  default-privileges rule that revokes it the project removes; and a grant to `PUBLIC` the project adds on an object that exists. It takes nothing away, so
  `--allow-destructive` does not cover it ([routine privileges](notes/routine-privileges.md), [type privileges](notes/type-privileges.md)).
- **Schemas are never dropped.** A schema the project no longer uses is left in place (its objects are dropped as usual), and `diff` and
  `publish` warn and name it. Drop it yourself if you no longer want it (see [Schemas](notes/schemas.md)).

Options:

- `--project <path>` - the project file (default `hkmast.json`).
- `--target-connection <connection-string>` - the database to update (the target). Without it, the `HKMAST_TARGET_CONNECTION` environment variable is
  used, then `targetConnectionString` from `hkmast.json`; one of the three is required.
- `--execute` - run the script, in a single transaction.
- `--source-connection [<connection-string>]` - use a live database as the desired state in place of the project's SQL files: the target is changed to match it
  ([Promoting between environments](#promoting-between-environments)). With no value it reads `HKMAST_SOURCE_CONNECTION`; only the option on the command line turns
  the mode on.
- `--dry-run` - print the script without running it, even with `--execute`.
- `--output <file>` - write the script to a file.
- `--allow-destructive` - let `--execute` run a script that can discard data or access (a dropped table (a foreign table too), column, materialized view,
  extension, or composite type field; a changed column type that can lose a value, so not a widening such as `varchar(50)` to
  `varchar(100)` or `int` to `bigint`; a label removed from an enum type that columns use; a field of a composite type that columns use
  changed to a type that can lose a value; a cast, operator, aggregate, rule, publication, event trigger, foreign server, or user mapping that is
  dropped and not created again; a revoked grant or role membership; or a changed owner). Without it, `--execute` refuses such a script and lists the operations.
- `--allow-superuser-statements` - let `--execute` run statements only a superuser can run: an event trigger created, changed, or dropped, a table's foreign-key triggers enabled or disabled (`ALTER TABLE ... TRIGGER ALL`),
  a function or procedure created or replaced `LEAKPROOF` or in an untrusted language (`c`, `internal`, `plpython3u`, ...), and a base type or its shell created, or its options changed with `ALTER TYPE ... SET`. Without it,
  `--execute` refuses such a script, even for a superuser; with it, a role that is not a superuser is refused before anything runs (see
  [Statements only a superuser can run](notes/superuser-statements.md)).
- `--apply-secrets [names]` - send the secrets of user mappings that already exist again, for a password that changed in `HKMAST_VAR_<name>`: every variable the
  project's user mappings name, or only those listed (a comma-separated list or the option repeated). A secret is otherwise sent only when its mapping is
  created. Each is an `ALTER USER MAPPING ... OPTIONS (SET password :'name')` in the script, filled in only by `--execute` ([foreign data](notes/foreign-data.md)).
  A name no user mapping's options use (a typo) is refused before anything runs, naming the variables the mappings do use.
- `--allow-lock-limit` - let `--execute` run a script estimated to need more locks than the server's lock table holds
  (`max_locks_per_transaction * (max_connections + max_prepared_transactions)`). Without it, `--execute` refuses such a script; from 80% of the table,
  `publish` warns.
- `--lock-timeout <duration>` - wait at most this long for each lock (`5s`, `500ms`, `2min`): past it, the script is rolled back and the
  statement that was waiting is named. Off unless given; a printed or written script starts with `SET lock_timeout`. It also bounds the wait
  for each lock taken while the server renders the project's objects to compare them, and while `publish` reads the database, before anything
  is written, as `diff --lock-timeout` does (`2s` when not given).
- `--concurrently` - after the transaction commits, build each new index on a table that already exists with `CREATE INDEX CONCURRENTLY`
  (a partitioned table's on each partition, then attached; an index the project writes `ON ONLY` a partitioned table stays in the transaction), swap in a changed index built under a temporary name, build a new unique key
  (or a primary key on columns already `NOT NULL`) as an index and add it `USING INDEX`, and validate each new foreign key and `CHECK`,
  added `NOT VALID` in the transaction or already so in the database. One statement at a time; a failed one has what it built dropped, and running it again does the
  rest. A printed or written script has these after a marked line (see [Locks and large tables](notes/locks.md#--concurrently)).
- `--tenants <identifiers>` - for a project with tenants, publish only these tenants (`--tenants acme,globex`; identifiers, not schema names); the
  shared changes are published either way.
- `--comments-only` - deploy only the script's `COMMENT ON` statements: no schema changes, grants, or owners, and not the `predeploy` or
  `postdeploy` script. A comment on an object the database does not have yet, such as a new table or column, is skipped with a warning
  that names it (see [Publishing only the comments](notes/comments-only.md)).
- `--exclude-grants`, `--exclude-role-memberships`, `--exclude-owners` - override the `hkmast.json` setting for this run; it applies to
  both the project and the database.
- `--erd [path]` and the other ERD options - also draw the tables.

Examples:

```sh
hkmast publish --project ./hkmast.json --dry-run
hkmast publish --output ./deploy.sql
hkmast publish --dry-run --quiet > deploy.sql
hkmast publish --dry-run --verbose
hkmast publish --dry-run --erd docs/model
hkmast publish --execute --target-connection "Host=localhost;Database=mydb;Username=postgres;Password=postgres"
hkmast publish --execute --allow-destructive --target-connection "Host=localhost;Database=mydb;Username=postgres;Password=postgres"
hkmast publish --execute --lock-timeout 5s --target-connection "Host=localhost;Database=mydb;Username=postgres;Password=postgres"
hkmast publish --execute --concurrently --lock-timeout 5s --target-connection "Host=localhost;Database=mydb;Username=postgres;Password=postgres"
hkmast publish --execute --allow-lock-limit --target-connection "Host=localhost;Database=mydb;Username=postgres;Password=postgres"
hkmast publish --execute --allow-superuser-statements --target-connection "Host=localhost;Database=mydb;Username=postgres;Password=postgres"
hkmast publish --comments-only --execute --target-connection "Host=localhost;Database=mydb;Username=postgres;Password=postgres"
hkmast publish --comments-only --output ./comments.sql
hkmast publish --execute --tenants acme,globex --target-connection "Host=localhost;Database=mydb;Username=postgres;Password=postgres"
hkmast publish --execute --exclude-role-memberships --target-connection "Host=localhost;Database=mydb;Username=postgres;Password=postgres"
```

### document

Writes the database's documentation: a data dictionary and an entity relationship diagram, as HTML, Markdown, and JSON. The dictionary
covers schemas; tables with their columns, keys, constraints, triggers, row-level security policies, and indexes; views; functions and
procedures; types; and sequences.

It documents the project's SQL files, or a live database with `--source-connection`, and the result is the same either way, because the
documentation lives in the database's own comments (`COMMENT ON`). A comment's text is the description, and lines starting with
`@tag: value` add structure:

```sql
COMMENT ON COLUMN app.customer.email IS $$
The address receipts and password resets are sent to.

@business-name: Customer Email
@pii: true
@classification: confidential
@retention-months: 84
@example: jane@example.com
@see-also: app.customer
$$;
```

Every tag is optional. The starter set is `@description`, `@business-name`, `@owner`, `@classification`, `@pii`, `@deprecated`,
`@since-version`, `@since-date` (ISO 8601), `@retention-months`, `@retention-date` (ISO 8601, UTC; not with `@retention-months`),
`@example`, and `@see-also`. Any other `@name: value` is kept as a custom attribute. [`documentation.md`](../documentation.md) has the
full rules and the output format.

- **A tag on the wrong kind of object** gets a warning, which does not change the exit code. `@pii` applies to tables, views, and
  columns; `@classification` and the retention tags to schemas, tables, views, and columns; `@example` to columns, constraints,
  routines, and types.
- **A tag whose value cannot be read** is shown with its object and listed in a summary. The files are still written, but the exit code
  is 1 unless you pass `--no-fail-on-doc-errors`.

Options:

- `--project <path>` - the project to document (default `hkmast.json`); not read with `--source-connection`.
- `--source-connection [<connection-string>]` - document a live database instead (the source). Given with no value, it reads the
  `HKMAST_SOURCE_CONNECTION` environment variable, then `sourceConnectionString` from `hkmast.json`; the variable and the file alone never make
  `document` read a database. Grants, role memberships, and owners are not read. A table another session holds `ACCESS EXCLUSIVE` for more than 2
  seconds stops `document` with an error that names it ([Reading the database](notes/locks.md#reading-the-database)).
- `--format <list>` - any of `html`, `markdown` (or `md`), and `json`, as a comma-separated list or the option repeated (default `html`
  and `json`).
- `--output <directory>` - where to write `database-documentation.html`, `.md`, and `.json`, relative to the folder of `hkmast.json` (to
  the current directory with `--source-connection`); default `docs`.
- `--existing overwrite|backup|keep` - what to do with a file already there. By default, a file `document` wrote (it has a
  `Generated by hkmast document` line) is backed up to `name.<yyyy-MM-dd-HH-mm-ss>.ext` (UTC), and any other file is kept and the new
  documentation goes to the stamped name, with a line saying so even with `--quiet`. The files are handled together. Old backups are
  not pruned.
- `--schemas <list>`, `--exclude-schemas <list>` - document only, or all but, the schemas named (a comma-separated list or the option
  repeated; not both; `public` only if named; an unknown name is an error). The diagram follows. Run the command once per schema for a
  document of each.
- `--no-fail-on-doc-errors` - exit with 0 even when a comment's tags have errors.

The HTML is one page with a contents list, the data dictionary, and the diagram, which Mermaid draws; the page loads Mermaid from a CDN,
so it needs internet access to show the diagram. The Markdown has the diagram in a `mermaid` block. The JSON is the canonical form
(`schemaVersion` 1). Schemas, constraints, triggers, and policies take their description from their comment like everything else, and so
do the columns of views and the fields of composite types. Not
documented yet: event triggers, extensions, cluster-wide objects, and comments on rules and on domain constraints (hkmast does not model
those comments).

Examples:

```sh
hkmast document
hkmast document --format html,markdown,json --output ./docs
hkmast document --source-connection "Host=localhost;Database=mydb;Username=postgres;Password=postgres" --format markdown
hkmast document --schemas billing --output ./docs/billing
hkmast document --existing overwrite --no-fail-on-doc-errors
```

### about

Prints what a bug report needs, in a form safe to paste into an issue. Run it in the folder you run the other commands in, with the same options,
and paste its output into the report.

- **hkmast:** its version (what `hkmast --version` prints), how it was installed (a .NET tool, a `.deb` or `.rpm` package, the Windows installer, an
  archive, or a build from source), the operating system and its architecture, the .NET runtime, and whether PostgreSQL's parser (libpg_query) loads
  on this machine. Without it hkmast can read no SQL ([troubleshooting](troubleshooting.md#unable-to-load-libpg_query)).
- **The project:** the `hkmast.json` it finds, or that it finds none, then the project's name and version, its source folder and number of SQL files,
  its schemas, search path, deploy scripts, what it leaves out of comparisons, and its tenants. The project is read, not built: `hkmast build`
  checks it.
- **The target and source databases:** where each connection string came from (the option, the environment variable, or `hkmast.json`, in the
  order the other commands take them), and the host, port, database, and user it names. Connected to, it adds the server's PostgreSQL version,
  whether the role is a superuser, and whether it can create temporary objects (without that, `diff` compares views, defaults, and other
  expressions as text, which can show changes that are not there).

A database it cannot reach within five seconds, or that refuses the login, is reported with the reason, and `about` still exits with 0; so does
a project it cannot find or read. It only reads: it changes nothing in a database. No password is ever printed; host names and paths are, so
remove them before pasting if they are private.

Options:

- `--project <path>` - the project to describe (default `hkmast.json`).
- `--target-connection <connection-string>` - the target database, as `diff` and `publish` take it; otherwise `HKMAST_TARGET_CONNECTION`, then
  `targetConnectionString` from `hkmast.json`.
- `--source-connection <connection-string>` - the source database, as `init` and `document` take it; otherwise `HKMAST_SOURCE_CONNECTION`, then
  `sourceConnectionString` from `hkmast.json`.

```text
hkmast 0.2.0+<commit>
  Installed as: a .NET tool
  Operating system: Ubuntu 24.04.1 LTS (X64)
  .NET: .NET 11.0.0 (linux-x64)
  PostgreSQL parser: loads (libpg_query, PostgreSQL 18's grammar)

Project: hkmast.json
  Name: shop (version 1.0.0)
  Source: sql (42 SQL files)
  Schemas: app, billing
  Search path: public

Target database: from the HKMAST_TARGET_CONNECTION environment variable
  localhost:5432, database shop_test, user postgres
  Server: PostgreSQL 17.2
  Superuser: yes; can create temporary objects: yes
Source database: none configured

No password is shown. Host names and paths are: remove them before pasting this into an issue if they are private.
```

Examples:

```sh
hkmast about
hkmast about --project ./db/hkmast.json
hkmast about --target-connection "Host=localhost;Database=app;Username=postgres"
```

## Promoting between environments

`--source-connection` on `diff` and `publish` (and on `build`) makes a live database the desired state in place of the project's SQL files; see
[workflow 3](../README.md#3-promote-one-database-to-another) and the full guide, [Promoting between environments](notes/promoting-environments.md). The rules, in short:

- **The target is the only database changed.** The source is read in one consistent snapshot, in short read-only transactions that hold no
  lock for the whole read ([Reading the database](notes/locks.md#reading-the-database)); a source that changes while it is read fails the run with exit code `1` and "the source
  database changed while it was read ... Run it again" ([details](notes/locks.md#a-source-that-changes-while-it-is-read)), and it must not be the target (the same host, port, and database, or the same server
  reached under another name, is refused). Every check `publish` makes runs against the target.
- **The direction is stated**: the first line of output is `Source A -> Target B`. `diff` marks `+` for the source only, `-` for the target only, `~` for both with a difference;
  what only the target has is dropped by `publish`, which needs `--allow-destructive`. `--format json` names both databases.
- **The project file is optional.** When present it still supplies `schemas` (scoping both databases), `searchPath`, the `exclude*` settings, and the `predeploy` and `postdeploy`
  scripts, which run against the target. A project with `tenants` is refused.
- **Environments differ in roles and grants**, so add `--exclude-owners`, `--exclude-grants`, and `--exclude-role-memberships`; they apply to both sides.
- **The source is read as `init` reads a database**, so what `init` cannot read ([`init`](#init) lists it) is not promoted.

## Options every command takes

### Help

`hkmast --help` (or `-h`) lists the commands. `hkmast <command> --help` shows that command's description, its options with the value
each takes, and examples.

### How much is printed: `--verbose` and `--quiet`

By default a command prints a header (the project, its source folder, and the number of files), any problems it found, and its result.

- `--quiet` prints only the result and the errors. It leaves out progress lines (`Loaded project:`, `No diagnostics.`,
  `Wrote deployment script:`, `Executed deployment script.`), warnings (a feature the server lacks; a missing tablespace or role on
  `--dry-run` or `--output`), and notices (`init`'s list of kinds it cannot read). `publish` still prints its script and `diff` its
  changes; errors and refusals still go to standard error, and the exit code is the same.
- `--verbose` also writes what the command is doing to standard error, each line starting `[verbose]`: the project file read, each SQL
  file parsed, the problems by severity, the server version, how long each step took, and the number of changes (`init` also names each
  file it writes). Standard output is unchanged, so `hkmast publish --dry-run --verbose > deploy.sql` still holds only the script.

They cannot be used together. The result goes to standard output and everything else to standard error, except that without `--quiet`
the header and problems go to standard output too (but to standard error for `build --format json` and `diff --format json`, so that standard output
holds only the JSON). Passwords are masked (`Password=*****`) in every line, at every level.

One line is written even with `--quiet`: the one saying `--erd` or `document` kept a file you wrote and put its output under another
name, because the output is not where you asked for it.

### Entity relationship diagram: `--erd`

`init`, `build`, `diff`, and `publish` take `--erd [path]`, which also draws the project's tables, columns, and foreign keys as a
[Mermaid](https://mermaid.js.org/) diagram. It is drawn from the project's SQL files, never from a database, and is not written if the
project has errors.

- `--erd` alone writes `erd-<yyyy-MM-dd-HH-mm-ss>.mmd` (UTC) beside `hkmast.json`; `--erd docs/model` writes `docs/model.mmd`. `build`,
  `diff`, and `publish` also write a `.md` that GitHub and VS Code render.
- `--erd-html` also writes a web page that draws the diagram in any browser.
- `--erd-schemas <list>` or `--erd-exclude-schemas <list>` draws only, or all but, the schemas named.
- `--erd-existing overwrite|backup|keep` says what to do with a file already at the path. By default a diagram `--erd` wrote earlier is
  backed up, and any other file is kept.

Because the path is optional, `--erd` takes the next word as its path unless it starts with `-`; put `--erd` last for the default name.
[Entity relationship diagrams](notes/erd.md) covers the file names, what is drawn, and the options in full.

---

[README](../README.md) · [All notes](notes/README.md)
