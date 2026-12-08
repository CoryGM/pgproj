# Real-world QA sweep

This runs pgproj over the schemas of real projects instead of PostgreSQL's regression SQL (see [`../README.md`](../README.md) for that harness). It was first run on
2026-10-13 and again on 2026-10-15 and before the 0.3.0 release. The sweep finds defects that small, hand-written test schemas do not: a statement nested too deeply, a rule on an
extension's view, a pgvector operator class, a schema too big for the server's lock table.

## The schemas

| Name | What it is | Source (pinned) |
|---|---|---|
| `northwind`, `chinook`, `pagila`, `adventureworks`, `temporal` | Well-known sample and product schemas | `pthom/northwind_psql`, `lerocha/chinook-database`, `devrimgunduz/pagila`, `lorint/AdventureWorks-for-Postgres`, `temporalio/temporal` |
| `synapse`, `synapse54` | The Matrix homeserver's full schema, version 72 (the upgrade target) and version 54 (the upgrade start) | `element-hq/synapse` (72 at a commit; 54 at tag `v1.30.0`) |
| `supabase`, `plausible`, `gitlab` | Large production schemas (GitLab's is 2,700 files and 4,000 indexes once scaffolded) | `supabase/postgres`, `plausible/analytics`, `gitlabhq/gitlabhq` |
| `musicbrainz` | The MusicBrainz database, 730 objects | `metabrainz/musicbrainz-server` `admin/sql`, eight files joined (see `fetch.sh`) |
| `osm` | The OpenStreetMap website's Rails schema (it needs PostGIS, so it runs on that image) | `openstreetmap/openstreetmap-website` |
| `starter`, `forum` | Hand-written application schemas in the PostGraphile style: policies, `SECURITY DEFINER` functions, triggers, roles and grants | `graphile/starter` (its first committed migration), `graphile/examples` (`db/100_jobs.sql` to `700_forum.sql`, joined) |
| `sbslack`, `sbtodo`, `sbpartitions` | Supabase's example apps: policies, auth triggers, a publication, declarative partitions | `supabase/supabase` `examples/` |
| `listmonk`, `guacamole`, `pdns`, `ttrss` | Small hand-written schemas that applications ship: enums, materialized views, partial indexes, triggers | `knadh/listmonk`, `apache/guacamole-client`, `PowerDNS/pdns`, `tt-rss/tt-rss` |
| `quartz`, `springbatch` | The table scripts two Java libraries ship | `quartz-scheduler/quartz`, `spring-projects/spring-batch` |

The files are other projects' work, under their own licences, so they are **not** in this repository. `fetch.sh` downloads them into `tools/diffqa/work/realworld/rw-data`
(not tracked). Each source is pinned to a commit or tag and each file is checked against its SHA-256, so a later run tests the same bytes. Seven files are made from the
downloads and loaded in place of them, because the originals do not load into the test database:

- `chinook_fixed.sql`: the script does `DROP/CREATE DATABASE chinook` and `\c chinook`, so it loads into a database of its own and leaves the test database empty.
- `musicbrainz2.sql`: adds the `cube` and `earthdistance` extensions and the collation its installer creates outside SQL, and drops its `BEGIN`/`COMMIT` and schema names.
- `supabase2.sql`: without the `supabase_vault` extension, which the pgvector image lacks.
- `starter2.sql`: the roles graphile-migrate fills in (`:DATABASE_OWNER`, `:DATABASE_VISITOR`) named `starter_owner` and `starter_visitor`, and the extensions its
  `afterReset.sql` creates first.
- `forum2.sql`: the `citext` extension, which the example's setup creates before its files.
- `sbslack2.sql`, `sbtodo2.sql`: a stub of what they use of a Supabase project (the `auth` schema's `users` table and `uid()`, `role()`, `jwt()`, and `uuid-ossp`
  in the `extensions` schema) before the example's own SQL. The slack example's last policy lacks its semicolon, which PostgreSQL refuses as pgproj does; it is
  put back, so the rest of the file is tested.

`runall.sh` creates the roles the Graphile schemas and the Supabase examples grant to (`starter_owner`, `starter_visitor`, `graphiledemo`, `graphiledemo_visitor`,
`authenticated`, `anon`, `supabase_auth_admin`) on the server first, as their installers would. `ttrss` reports one load error that is not one: a `NOTICE` that
names its table `ttrss_error_log`.

## Running it

You need Docker, the .NET SDK, `curl`, Python 3, and Git Bash or another POSIX shell. Every command runs through the engine, `PgProj.Engine`, so that is where a defect found here usually is.

No server publishes a host port. The servers and pgproj share a Docker network of their own (`rwqa`, or `RW_NETWORK`): `runall.sh` publishes a self-contained
`linux-x64` build of this checkout into `work/realworld/rw-tools/pgproj-linux` and runs each command in a container (`mcr.microsoft.com/dotnet/runtime-deps:10.0`)
with `work/realworld` mounted at `/work`, so the sweep also tests the Linux build that is shipped. `psql` and `pg_dump` run in the server's container.

```sh
tools/diffqa/realworld/runall.sh        # fetches, builds, makes the network and servers, runs everything, removes them and their volumes (KEEP=1 keeps them)
```

Run only one at a time: every run deletes `work/realworld/rw-out`. For one schema, after a `runall.sh` with `KEEP=1` (or with the network, a server on it, and
the build made the same way):

```sh
tools/diffqa/realworld/fetch.sh synapse
tools/diffqa/realworld/rw.sh <name> <file> <container> [written]
```

For each schema `rw.sh` loads the file into a database and prints one line per step:

- **`source objects`:** how many tables, views, and the like the load made. If it is 0, the script loaded into some other database or failed, and the rest of the run proves
  nothing. Read it first.
- **init path:** `init --report`, `build`, `publish --execute` into an empty database, `diff` against the source and the published database, and `pg_dump --schema-only` of both
  compared twice: without owners and privileges (`-O -x`), and with them.
- **kept script:** the script `publish --output` writes for another empty database, run with `psql -v ON_ERROR_STOP=1 -f` as a user would (it carries its own
  `BEGIN` and `COMMIT`), then `diff` and the same two dump comparisons.
- **written path** (with `written`): the file itself as a project, with `build`, `publish`, `diff`, and the dump compared. Some files fail here for reasons of their own: a
  `SET search_path` between schemas, which pgproj ignores, an extension the image lacks, or an installer step outside the file.

`runall.sh` adds, per schema, a second `publish` (it must propose nothing), `diff --exit-code` (0), and `document` (no errors); GitLab on a server with
`max_locks_per_transaction=256` (the default table refuses it, G-280); and the Synapse v54 to v72 upgrade with `--concurrently` and `--lock-timeout`.

## Reading the result

A clean init path is: build 0 errors, `diff` 0/0/0 both ways, 0 dump differences (with and without owners and privileges), second `publish` nothing,
`diff --exit-code` 0; a clean kept script: one `BEGIN` and one `COMMIT`, `psql` exit 0, `diff` 0/0/0, 0 dump differences. A GitLab dump differs in partition index names
(the G-237 limit), and Synapse's upgrade differs from a fresh v72 in one column's position; both are known. Anything else is a candidate gap: confirm it, then open it as a gap
issue. Output is in `work/realworld/rw-out/<name>/` (`init.log`, `build.log`, `publish.log`, `init.diff`, `written.diff`, the scaffolded project, and the docs).
Not yet run: the Synapse upgrade with millions of rows in `events`.

## Schema-history replay (G-418)

The sweep above publishes each schema into an empty database. `history.sh` publishes over a database that already exists, as users do, with real changes: for each
project it takes a run of consecutive commits that changed the project's schema file, and replays them in pairs.

| Project | File | Commits (pinned, oldest to newest) | Server |
|---|---|---|---|
| `discourse` | `discourse/discourse` `db/structure.sql` | 8, from `3e830cf9` to `cb7d0b7c` (2026-11-25 to 2026-11-30) | `pgvector/pgvector:pg18` |
| `osm` | `openstreetmap/openstreetmap-website` `db/structure.sql` | 8, from `db979289` to `0c670dc3` (2025-12-18 to 2026-11-23; PostGIS is enabled along the way) | `postgis/postgis:17-3.5` |
| `gitlab` | `gitlabhq/gitlabhq` `db/structure.sql` | 6, from `89a7f30c` to `70867a68` (2026-10-21 to 2026-10-22) | `pgvector/pgvector:pg18` with `max_locks_per_transaction=256` (G-280) |

Mastodon and Forem keep their schema as `db/schema.rb` (Ruby), not SQL, so they are not used; Synapse's history is a series of migration steps rather than a whole schema
per commit, and its v54 to v72 upgrade is in the sweep already. As with the sweep, the files are downloaded (into `work/realworld/hist-data`, not tracked) and each is
checked against its SHA-256.

```sh
tools/diffqa/realworld/history.sh             # every project; NO_BUILD=1 reuses the Linux build, KEEP=1 keeps the servers
tools/diffqa/realworld/history.sh discourse   # one project
```

For each commit: the file is loaded with `psql` into a source database, `init` scaffolds it (the project a user would have), and the project is published into an
empty database. For each pair of neighbouring commits n and n+1: n's published database is copied, one row is put into every table that can take one (a value for each
`NOT NULL` column without a default, chosen from its type; foreign keys are not checked, `session_replication_role = replica`; a table that refuses is skipped and
counted), the rows of each table are counted, n+1's project is published over it (a `--dry-run` first, whose warnings are kept), and then:

- **publish over:** its exit code;
- **diff --exit-code:** 0 when a second publish would change nothing;
- **dump vs fresh n+1:** the lines in which its `pg_dump --schema-only` (without owners and privileges) differs from the fresh publish of n+1;
- **rows lost (warned):** the tables both versions have whose row count fell, and how many of those the dry run named.

The table is written to `work/realworld/hist-out/report.md`, and each commit's logs, dumps, row counts, and diff to `work/realworld/hist-out/<project>/<commit>/`.
A clean pair is exit 0, `diff --exit-code` 0, 0 dump lines, and no rows lost; anything else is a candidate gap. The row check sees only tables with a row in them: a
table the fill step skipped, and a table only one version has, are not checked.

First run on 2026-12-06 (with the code for 0.5.0): Discourse and OpenStreetMap clean (14 pairs); every GitLab pair refused by G-423 (its partitions' indexes on
`ci_runners` attached to the wrong parents in the base database), so GitLab's replay waits on that gap.

## A project of your own (G-445)

The sweep's main path tests SQL that `init` wrote, so it says little about SQL a person wrote: a name PostgreSQL gives back another way, a comment on one overload of
several. `project.sh` takes a real pgproj project from anywhere on the machine (it is copied into `work/realworld/project`, not tracked, and never written to) and
checks this checkout's build against it. **Run it on at least one real project before each release.**

```sh
tools/diffqa/realworld/project.sh <directory that holds pgproj.json>
EXPECTED_WARNINGS="missing function 'public.unaccent'" BASE_VERSION=0.5.0 tools/diffqa/realworld/project.sh <directory>
```

It exits 0 only when every check passes:

- **reference:** plain `psql` runs the project's own files in a database of its own, so pgproj is not judged by itself. A file that needs a later one waits for the next
  pass; files that need each other run statement by statement. Two `CREATE TABLE`s with inline foreign keys to each other cannot be run that way, and the check
  says so.
- **build:** no errors, and no warnings but those `EXPECTED_WARNINGS` matches (a call to an extension's function is always one).
- **publish** into an empty database, with the project's pre- and post-deploy scripts: `diff --exit-code` 0, a `pg_dump --schema-only` equal to the reference's (comments,
  owners, and privileges included), and a second publish that makes no constraint, index, trigger, routine, or relation again (their OIDs are compared).
- **upgrade:** the last release (downloaded, checked against its `SHA256SUMS.txt`) publishes into an empty database and this build publishes over it: the same `diff`
  and dump.
- **init** from the reference: no warnings, and `diff --exit-code` 0.

## Random edits to a scaffolded schema (G-419)

The project `init` scaffolds for each schema (`work/realworld/rw-out/<name>/init`) can also be given to the schema mutation fuzzer, which makes random edits
to it and publishes each over a database made from the original: `PGPROJ_FUZZ_PROJECT=<that directory>`, on the image the schema needs. See `DEVELOPING.md` §7.
