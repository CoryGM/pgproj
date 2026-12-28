# Changelog

All notable changes to the Hidden Key Model and Schema Tool (`hkmast`, called `pgproj` before 0.6.0) are recorded here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and versions follow [Semantic Versioning](https://semver.org/). A version is the git tag `vX.Y.Z` that produced its release
(see `DEVELOPING.md`, "Releasing"); the section under a version heading is what that release's notes on GitHub say.

## [Unreleased]

## [0.6.0] - 2026-12-28

### The name

- **pgproj is now the Hidden Key Model and Schema Tool, and its command is `hkmast`.** The packages are named `hkmast` too, so install `hkmast` and remove `pgproj`; an
  update of `pgproj` does not bring it. There is no `pgproj` command any more: change it in your scripts and pipelines.
  [Moving from pgproj to hkmast](docs/notes/renamed-from-pgproj.md) has every step.
- **The other old names are read until 1.0.** `pgproj.json` (now `hkmast.json`) and the `PGPROJ_*` environment variables (now `HKMAST_*`) give a warning; `-- pgproj: run when=`
  in a deploy script and `current_setting('pgproj.tenant_schema')` in a tenant's work as before. When both names are there, the new one is used.
- **The project moved to <https://github.com/HiddenKeyAdventures/hkmast>.** GitHub redirects the old address. Build provenance of 0.5.1 and earlier is checked with
  `gh attestation verify <file> --owner CoryGM`.
- **The first apt and dnf address, `corygm.github.io/pgproj`, no longer works.** If you installed before 0.5.1 and haven't switched,
  [change it to `packages.hiddenkeyadventures.com`](docs/troubleshooting.md#the-apt-and-dnf-repositories-have-a-new-address).
- **The Linux signing key is the same, with a new name on it:** `hkmast release signing (Hidden Key Adventures, LLC)`. The fingerprint has not changed, so a key you already
  imported keeps working.
- **The library `PgProj.Engine` is now `Hkmast.Engine`,** with `Hkmast` namespaces and `HkmastEngine` for `PgProjEngine`. Nothing else in its API changed. The build error
  `PGPROJ001` is `HKMAST001`.

### Commands

- **A `publish` that loses its connection says what was applied:** it said only `Exception while reading from stream` or `Connection is not open`. Now it names the statement and
  says that nothing was applied, or, with `--concurrently`, which steps after the commit are left. When the connection is lost during the `COMMIT` itself, it says that the
  outcome isn't known and how to find out. One lost after everything was done is no longer reported as a failure. See
  [locks and large tables](docs/notes/locks.md#--concurrently).

- **`publish --concurrently` validates every foreign key and `CHECK` after the commit:** one the database already had `NOT VALID`, such as after a publish that stopped partway,
  was validated inside the transaction, which held its other locks for as long as the scan took.

- **`publish --concurrently`, run again after it stopped partway, uses the indexes that were finished:** it dropped them, inside its transaction, and built them again. Now a
  changed index waiting under its temporary name is swapped in, a key is added using its index, and a partitioned table's index gets only the partitions it lacks. A lock
  not granted in time while one is put in place no longer drops it.

- **`init` says that it doesn't read a column's statistics target and options** (`ALTER COLUMN ... SET STATISTICS`, `SET (n_distinct = ...)`), in its help, its output, and its
  report: they were left out without a word.

- **A statement of `publish --execute` runs as long as it takes:** each stopped after 30 seconds, the database driver's default, with only `Exception while reading from
  stream`, so an index build, a table rewrite, or a deploy script that moves data failed partway. A `Command Timeout` the connection string gives still applies, and the
  error now names it. See [locks and large tables](docs/notes/locks.md#--lock-timeout).

- **A default on a table the project drops no longer stops the publish, and refusals say what they mean:** a column default (or a domain's `CHECK`) that uses a
  routine dropped and created again was refused when its table (or domain) is dropped in the same publish, though the script runs; it now goes with its
  table. A refused default is listed as the table's (`[Table]`, not `[View]`), and a domain's `CHECK` as the type's; a rule and a server are named without the
  kind their key carries (`other.x.r`, not `rule:other.x.r`), in refusals and in `diff`'s list; and a type that becomes an enum says that it changes its kind,
  not that it loses a label. `build` reports a text search dictionary without `TEMPLATE` as an error; publish wrote it as invalid SQL. See
  [dependent objects](docs/notes/dependent-objects.md) and [text search](docs/notes/text-search.md).

- **A child's comment on a column it inherits is deployed:** `COMMENT ON COLUMN child.col` on a column the child takes from its parent (with `INHERITS`, or a
  partition's) was dropped without a word, so it was never deployed and `diff` never compared it, on either side. It is now the child's own, and
  `build` warns about a comment on a column the table does not have. See [inheritance](docs/notes/inheritance.md).

- **A partition's `NOT NULL ... NOT VALID` is deployed:** on PostgreSQL 18 it was left out of the script and of what `diff` read from the database, so an
  attached partition's never stopped showing as a change, and a `PARTITION OF` partition's was dropped with a warning that the column was not declared, and
  published without a word on PostgreSQL 14 to 17. It is now added after the partition exists, read back, and refused before 18 like any other. See
  [PostgreSQL versions](docs/notes/postgresql-versions.md).

- **An empty libc locale, an ordered-set aggregate with no direct arguments, and `"x"END` are deployed as written:** a libc collation with
  `LOCALE = ''` was written without it, which PostgreSQL refuses (`42P17`); an ordered-set aggregate with only `ORDER BY` arguments was deployed, and read from
  the database, as a plain one, so `diff` never saw the difference; and `END` right after a quoted identifier (`"x"END`) in a routine body or a deploy script
  was missed by the statement splitter, which joined the next statement to it (`42601`). See [collations](docs/notes/collations.md) and
  [aggregates](docs/notes/aggregates.md).

- **Three changes the server refused are deployed or refused up front:** a range type whose subtype or another option changes was dropped under the
  columns that use it (`2BP01`); it is now refused before anything runs, naming them. A column over sixteen or more domains moved to an enum was cast
  directly (`42846`); the whole chain of domains is now followed, and the value goes through text. A trigger the project drops from a table that states
  `ENABLE TRIGGER ALL`, with a foreign key, had its old state written again after it was dropped (`42704`); it is now left out. See
  [enum types](docs/notes/enum-types.md) and [ALTER TABLE](docs/notes/alter-table.md).

- **A child's generated column keeps up with a change to its parent:** with `INHERITS`, a child's generated column renamed and made ordinary was renamed after the parent
  dropped a column it used, one changed to use a column the child adds was changed after the parent dropped the old one, and PostgreSQL refused both (`2BP01`); and a
  child's own expression was replaced by the parent's new one when the parent's column was made again, so the next `diff` showed the change again. Each now publishes:
  the child's column is dealt with first (the column it uses added just before; changing an expression in place needs PostgreSQL 17 or later), or, with an expression
  of its own, is left as it is while the parent's is dropped alone. See [inheritance](docs/notes/inheritance.md).

- **Drops wait for what uses the object in the database:** `publish` dropped an object while something still used it, and PostgreSQL refused the script: a
  view the project no longer has use a view whose columns change, an enum that loses a label while its column moves to text, a table replaced by a view that
  other views use, and a table and an index that swap names. See [dependent objects](docs/notes/dependent-objects.md#drops-that-wait-for-what-uses-the-object-in-the-database).

- **Identity changes are deployed in full:** an identity's stated `NO MINVALUE` and `NO MAXVALUE` were ignored, so the live limits stayed and `diff` said
  nothing; an identity column that became a plain column with a default never got the default; and a column with a default that became an identity failed
  (`column ... already has a default value`). The limits are now compared and set, the default is set after `DROP IDENTITY`, and the old default is dropped
  before `ADD GENERATED`. See [identity columns](docs/notes/identity-columns.md).

- **A column moved to another composite type keeps every nested field's value:** a value nested more than 16 levels deep, or in a field whose type's name
  ends in brackets (`"p[1]"`), was read by position, so reordered fields were swapped with no sign, and a type named `"p]"` was refused as an array. Each
  level is now rebuilt by field name. See [composite types](docs/notes/composite-types.md#moving-a-column-to-another-composite-type).

- **A base type's `ALIGNMENT` is read as PostgreSQL stores it, however it is written:** `char` and `float8` were read as `int4`. So `diff` reported a type written with
  `float8` changed after every `publish`, and missed a change between `char` and `int4`. An `ALIGNMENT` or `STORAGE` written in quotes (`'char'`, `'main'`) was read
  as the default too. What `publish` deploys was always the statement as written. See [base types](docs/notes/base-types.md#how-it-is-compared).

- **`diff` shows a rename only when `publish` makes it:** a column marked `-- @renamed-from: a` in a table that still has a column `a` was shown by `diff` as a
  rename of `a`, while `publish` added the column and kept `a`. `diff` now shows the added column, and `build`, `diff`, and `publish` warn at the column that it is not
  renamed. See [renaming columns](docs/renaming-columns.md).
- **A column named with its own table is compared as PostgreSQL stores it:** `CHECK (t.qty > 0)` or `CREATE INDEX ON t (lower(public.t.email))` is stored without the
  table, so `diff` reported it changed after every `publish`, and `publish` dropped and made it again: a constraint, an index, or extended statistics, and a generated
  column was dropped and added. This held in a `CHECK`, an exclusion constraint's `WHERE`, an index's key and predicate, a generated column, a partition key,
  extended statistics, and a publication's row filter. A `CHECK` naming a quoted table (`"Orders".status`) failed the build. What `publish` deploys is the expression as written. See
  [what is deployed](docs/notes/deployed-as-written.md).
- **`build` refuses a `CHECK` or an index that names a column its table doesn't have:** the name was looked for in other tables, or passed over, so
  `CHECK (x > 0)` was bound to another table's `x`, `CREATE INDEX ON t (nope)` was accepted, a qualifier matched the table ignoring case (`"T".a` for `t`), and an
  index on a table missing from its schema was bound to one of the same name in another schema. `publish` then failed on the server, which refuses each one. As in
  PostgreSQL, a column in a `CHECK`, an index key, an index expression or an index predicate is now looked for only in its own table, and a qualifier must name that
  table exactly.
- **A quoted name with capitals or spaces works in a `CHECK` and an index predicate:** `CHECK ("Amount" > 0)` and `WHERE "Amount" > 0` reported
  `references missing column 'amount'`, because the name was lower-cased, and a column `" x"` was read as `x`. A table with columns `a` and `" a"` was reported as
  having duplicate columns, a qualifier `"T"` in a `CHECK` matched the table `t`, and a schema made of spaces was read as no schema. As in PostgreSQL, a quoted name is
  now kept exactly as written, case and spaces included.
- **`build` refuses a `DEFAULT` that names a column, and reports a column written twice instead of crashing:** `b int DEFAULT a` (or `t.a`, or
  `public.t.a`) was accepted, and `publish` then failed on the server, which does not allow a column reference in a `DEFAULT`. A bare name that was no column
  (`DEFAULT nope`) was passed over, and a qualified one was only a warning when `schemas` was empty. A table with the same column twice (`a int, a int`, or `a int, A int`) stopped `build` with an internal error; it is
  now reported once, as `contains duplicate column 'a'`, as PostgreSQL refuses it.
- **`build` refuses a built-in type's name in another schema:** `public.int4` or `app.text` was read as the built-in `int4` or `text`, so `build` passed and
  `publish` failed on the server (`type public.int4 does not exist`). A project's own type named like a built-in (`CREATE TYPE public.int4`) was read as the
  built-in when written `public.int4`. As in PostgreSQL, a built-in type is now only a bare name or one in `pg_catalog`, and a name in any other schema is that
  schema's type or a missing type.
- **A table can be made with `LIKE` from one whose expressions name it:** with `CHECK (p.c > 0)`, or an index `WHERE p.c > 0`, on the source `p`, `build` said that the
  copy `references unresolved identifier 'p.c'`. The copy's expressions are now about the new table, as in PostgreSQL. See [`LIKE`](docs/notes/table-like.md).
- **`LIKE` finds its source as PostgreSQL does:** a table copying a view or a materialized view (`LIKE app.v`) failed `build` with `references missing
  table`, besides the warning that hkmast cannot know a view's columns; it now gets only the warning. An unqualified source took a table of that name in any
  schema over a composite type in a schema earlier on the search path; the first table, view, or composite type along the path is now the source.
- **`build` refuses a comment on a table, a column, or an index the project does not have:** `COMMENT ON COLUMN public.t.zz`, `COMMENT ON COLUMN
  public.missing.c`, `COMMENT ON TABLE public.nope`, and `COMMENT ON INDEX public.nothing` were dropped without a word, and `publish` then failed on the
  server, which refuses each one. They are now errors in the project's `schemas` and warnings outside them, like any reference `build` cannot resolve.
- **A serial's or an identity's sequence gets the name PostgreSQL gives it:** hkmast named it `<table>_<column>_seq` whatever else the project had. When a
  sequence of that name was in the project (`CREATE SEQUENCE public.t_a_seq` beside `t (a serial)`), the serial took it over as its own, so `publish` used the
  wrong sequence; a table, a view, an index, a key or a composite type of that name made the deploy fail. Now, as in PostgreSQL, the name steps to `..._seq1`,
  `..._seq2`, and so on while a relation of the schema has it, a long name is clipped to 63 bytes as the server clips it, and a serial's default names the
  sequence chosen. Such a project re-diffs empty after `publish`. A database that `publish` made from such a project with an earlier version differs from it:
  `diff` shows the serial's sequence as added and its column's default as changed.
- **`build` refuses a partition attached with columns unlike its parent's:** a partition made first and attached with a column its parent lacks built
  without a word and failed on the server; one that lacked a column, or had another type, collation, generated kind, an identity, or no NOT NULL where the
  parent has one, was deployed with its parent's columns instead of its own. Each is now an error, as PostgreSQL refuses the attach. A column the parent
  gets by `ALTER TABLE ... ADD COLUMN` is added to its partitions, as PostgreSQL adds it: a partition created with its own columns (for a NOT NULL of its own
  name) was deployed without it, and the attach failed, and one in a column order of its own lost that order. So is a NOT NULL constraint of the parent's own
  (`CONSTRAINT n NOT NULL b`), which PostgreSQL adds to the partitions too.
- **A SQL-standard routine body without `LANGUAGE` is `LANGUAGE sql`:** `CREATE FUNCTION f() RETURNS int RETURN 1` and a `BEGIN ATOMIC` body with no
  `LANGUAGE` failed `build` with two errors, where PostgreSQL makes them `LANGUAGE sql`; they now build and publish. A quoted body without `LANGUAGE` is still
  refused, with one error instead of two, for a procedure too (a procedure was deployed as `LANGUAGE sql`). A SQL-standard body written in another language
  (`LANGUAGE plpgsql RETURN 1`) is refused, as PostgreSQL refuses it.
- **A partition's index matches its parent's as PostgreSQL stores the keys:** a key written `((b COLLATE "C"))` was an expression, so attaching it to a
  parent index on `(b COLLATE "C")` failed `build` (PostgreSQL stores both as the column `b` with collation `C`), and rival indexes were missed the same
  way. A column key with a collation on one side only (`(b)` and `(b COLLATE "C")`) was taken as equivalent, and the attach then failed on the server; it
  is now refused by `build`.
- **`build` refuses a comment on anything the project does not have, or has as another kind:** `COMMENT ON TYPE public.nope`, `COMMENT ON TRIGGER nope ON public.t`,
  `COMMENT ON COLUMN` of a view's or composite type's missing column, or `COMMENT ON TABLE` of a view was dropped without a word, and `publish` then failed on
  the server. Every kind of object is now checked, not only tables, columns and indexes. See
  [comments](docs/notes/storage-partitioning-and-comments.md).
- **A name read without its schema finds a sequence where PostgreSQL does:** `FROM s` was taken for a table or view in a later schema of the `searchPath` when an earlier
  one had a sequence `s`, so the view was ordered and checked against the wrong object. A sequence read this way that is only in a schema off the path is now a
  `build` error, as a table is. See [schemas](docs/notes/schemas.md).
- **A partition without its parent's CHECK is refused:** a table attached with `ATTACH PARTITION` that lacks a CHECK of its parent's, or any partition with another
  one of that name, built, and the server refused it. Each is now a `build` error. See
  [partitions](docs/notes/storage-partitioning-and-comments.md).
- **`ADD GENERATED ... AS IDENTITY` on a column that may be null is refused:** PostgreSQL wants the column NOT NULL first; `build` took the statement and made
  it so. A NOT NULL in the column's definition, a constraint, or the primary key counts, in any file.
- **A statement about a column its table does not have is refused:** `ALTER COLUMN z SET DEFAULT`, `ADD CONSTRAINT ... NOT NULL z`, `COMMENT ON COLUMN` on a
  child or a partition, and a `DEFAULT` or `NOT NULL` in a partition's list were warnings, and the statement was ignored; each is now a `build` error at the
  statement, as in PostgreSQL. A statement about a column that `ADD COLUMN` adds in another file is applied whichever file is read first.
- **A column default may call a function that reads its own table:** `a int DEFAULT f()`, where `f` selects from that table, was refused as a dependency cycle.
  `publish` now creates the table, then the function, and then sets the default ([function calls](docs/notes/function-calls.md)). And when two dependency
  cycles share an object, each is explained; the first was explained twice.
- **Two warnings about missing objects look in the right schema:** a PL/pgSQL body reading a missing table in a schema the project declares only with
  `CREATE SCHEMA` is warned about, as for its other schemas; and a foreign key to a table in another schema (`a.c REFERENCES b.p`) no longer warns about a
  missing column in `a.p`.
- **Sequence options PostgreSQL refuses are refused by `build`:** `INCREMENT BY 0`, `AS numeric`, a `MINVALUE` or `MAXVALUE` outside the type, a `MINVALUE`
  not below the `MAXVALUE`, a `START` outside them, and `CACHE 0` built without a word and failed at publish; they are now errors in PostgreSQL's words, for an
  identity column's options too. So is `nextval('')`.
- **A base type's support function given as a quoted string is read:** `CREATE TYPE ... (INPUT = 't_in', ...)` lost the function, and with it the type's
  dependency on it. A quoted string is one name, as in PostgreSQL, so `'app.t_in'` is a missing function. An unqualified support function is found along
  the search path; one only in the type's own schema, off the path, which PostgreSQL refuses, is now an error.
- **More unqualified names are found along the search path, as PostgreSQL finds them, not in the object's own schema:** a view's cast type (`'a'::mood` in
  `app.v` bound `app.mood` when the path was `public` and `public.mood` existed); a table, view, or sequence in a PL/pgSQL body, which PostgreSQL looks up on the
  search path when the routine runs (one the path does not find is now a warning, where it was taken from the routine's schema silently; a routine's own
  `SET search_path` is followed); and a type or collation in a publication row filter, refused now for the reason PostgreSQL gives. An operator on types in
  `public` no longer depends on another schema's operator of the same name, and one in an earlier schema of the path hides one with the same operand types,
  as in PostgreSQL; the extra dependency could make a false cycle.
- **`ALTER FUNCTION`, `PROCEDURE`, or `AGGREGATE ... OWNER TO` finds the routine by its exact argument types:** `ALTER FUNCTION app.f(app.mood)`
  set the owner of `app.f(app."Mood")`, which PostgreSQL refuses. Argument types that no routine of that name in the project has are now an error, not a
  warning.
- **`diff` compares more definitions as PostgreSQL stores them:** a domain `CHECK` with a cast of `VALUE` to its own type (`VALUE::integer > 0` over
  `int4`), and one over a `varchar` (`VALUE <> ''`, stored with a `::text`), read as changed after every publish when the server's rendering was not
  available; a table `CHECK` on a value cast to `varchar` (`c::varchar <> ''`) the same. A typed table's `WITH OPTIONS COLLATE`, which PostgreSQL ignores,
  was taken as the column's collation, so the project and the database never agreed. White space inside a string constant in a routine's body (`'A  B'`
  changed to `'A B'`) was no change without the server's rendering, and a value with two quotes in a row compared as one with one.

- **A CHECK repeated in a `PARTITION OF` list no longer shows as a change:** with no `ALTER TABLE` in the project, `diff` added the partition's copy of its parent's
  CHECK every time, though PostgreSQL had merged the two. A table made with `LIKE` from a partition that states its parent's CHECK also gets it, in every project. See
  [partitions](docs/notes/storage-partitioning-and-comments.md).

- **A partition with its own column order is added to a parent with a CHECK:** `publish` created the partition without the parent's CHECK, and the server refused to
  attach it (`child table is missing constraint "k"`), nothing applied. It is now created with every CHECK the parent has by then. See
  [partitions](docs/notes/storage-partitioning-and-comments.md).

- **An unqualified comment on a constraint, trigger, policy, collation, statistics or text search object is deployed:** with a `searchPath`, `COMMENT ON CONSTRAINT k ON t`
  was dropped without a word when `t` is in another schema than `public`, or than the path's first. Each comment now goes on the object the `searchPath` finds, as one
  on a table does. See [comments](docs/notes/storage-partitioning-and-comments.md#comments).

- **The unqualified table of `CREATE STATISTICS`, `CREATE PUBLICATION` or `ALTER PUBLICATION` is found along the `searchPath`:** it was taken to be in the path's first
  schema, so `publish` failed (`relation "app.t" does not exist`) when it is in a later one. An `ALTER TEXT SEARCH DICTIONARY` or `CONFIGURATION` on an object of a later
  schema was ignored with a warning, and is now applied. See [publications](docs/notes/publications.md), [statistics](docs/notes/extended-statistics.md) and
  [text search](docs/notes/text-search.md).

- **The owner of an unqualified collation, statistics object, operator, or text search dictionary or configuration is set:** with a `searchPath`, `ALTER COLLATION co OWNER TO r`
  was ignored with a warning when `co` is in another schema than the path's first. It is now looked up along the path, as in the `OWNER TO` of a table. See
  [owners](docs/notes/owners.md).

- **A text search mapping's unqualified dictionary is the one PostgreSQL finds:** `ALTER TEXT SEARCH CONFIGURATION public.cf ... WITH di` took `di` from the configuration's own
  schema, so with a `di` in two schemas `publish` could map the wrong one without a word, and with one only elsewhere on the `searchPath` `diff` was never empty. It is now
  looked up along the path, PostgreSQL's own dictionaries first, and so is the configuration in `COPY = ...`. A name that is only in a schema off the path, which PostgreSQL
  would refuse, is now a `build` error: write its schema, or add it to `searchPath`. See [text search](docs/notes/text-search.md).

- **A routine named with its argument types is found by its name and types together:** with a `searchPath`, `f(int)` in a `GRANT`, `REVOKE`, `COMMENT ON`, or `OWNER TO` was looked for
  in the first schema with any `f`. With `app.f(text)` and `public.f(int)`, the grant failed at `publish`, the owner was a `build` error, and the comment was ignored with a
  warning. It is now the first along the path with those types, and a type written without a schema (`f(mood)`) is looked up along the path too. See
  [privileges on functions](docs/notes/routine-privileges.md) and [owners](docs/notes/owners.md).

- **A comment on `f(mood)` no longer goes on `f("Mood")`:** `COMMENT ON` a routine, and a `GRANT ... ON ROUTINE`, compared argument types without regard to case, so with both
  overloads the wrong one could get the comment.

- **The function of a cast, an operator, an aggregate or a trigger is found by its name and argument types:** with a `searchPath`, one written without a schema was the first of that
  name, whatever its types. With `app.e(text, text)` and `public.e(int, int)`, `CREATE OPERATOR ... (LEFTARG = int, RIGHTARG = int, FUNCTION = e)` failed at `publish`, and so did a
  cast and an aggregate, while a trigger was reported as modified by every `diff`. See [function calls](docs/notes/function-calls.md).

- **A routine named without its argument types must be the only one on the `searchPath`:** with `app.f(text)` and `public.f(int)`, `COMMENT ON FUNCTION f`, `GRANT ... ON FUNCTION f`
  and `ALTER FUNCTION f OWNER TO` were applied to `app.f` without a word, where PostgreSQL refuses them. Each is now a `build` error that names both: write the argument types. When
  the earlier schema has only a procedure of the name, `ON FUNCTION f` is now the function in the later one. An `OWNER TO` for one of two routines of a name in one schema, which was
  ignored with a warning, is an error too. See [owners](docs/notes/owners.md) and [privileges on functions](docs/notes/routine-privileges.md).

- **A cast's function may be written without its argument types:** `CREATE CAST (public.c AS int) WITH FUNCTION public.f` was read as `public.f()`, so `build` passed and `publish`
  failed with `function public.f() does not exist`. It is now the one function of that name, as in PostgreSQL, and a `build` error when there are two. See
  [function calls](docs/notes/function-calls.md).

- **A cast, an operator or an aggregate that names a missing function is reported:** `build` said "No diagnostics", and `publish` failed. It is now reported as for a trigger or a
  view: an error when the project lists its `schemas`, or a warning when it doesn't or when it declares an extension, whose function it may be. See
  [function calls](docs/notes/function-calls.md).

### Documentation

- **[Why hkmast?](docs/why-hkmast.md) covers pgschema,** another open-source tool that deploys a PostgreSQL schema from SQL files: what each does, and which fits when.

## [0.5.1] - 2026-12-08

### Installing

- **The apt and dnf repositories have a new address, `https://packages.hiddenkeyadventures.com`.** If you installed pgproj from `corygm.github.io/pgproj`, switch to it: the
  old address still works, but will stop in a later release. The signing key is the same. Packages are now downloaded from this project's GitHub releases, so a firewall
  must allow `github.com` and `release-assets.githubusercontent.com`.

  ```sh
  # Debian, Ubuntu
  sudo sed -i 's|https://corygm.github.io/pgproj|https://packages.hiddenkeyadventures.com|' /etc/apt/sources.list.d/pgproj.list
  # Fedora, RHEL
  sudo sed -i 's|https://corygm.github.io/pgproj|https://packages.hiddenkeyadventures.com|' /etc/yum.repos.d/pgproj*.repo
  ```

### Commands

- **A `CHECK` that names a `public` function or type with its schema is no longer dropped and added by every publish:** PostgreSQL gives `CHECK (public.is_ok(a))` back
  as `CHECK (is_ok(a))`, and `diff` took the two names for two functions. Each publish scanned the table again under an `ACCESS EXCLUSIVE` lock.

- **A comment on a function, procedure or aggregate with an array argument goes on it:** `COMMENT ON FUNCTION f(integer[])` was read as `f(integer)`, so the comment was
  ignored with a warning, or put on that overload. For a name with no overloads this worked before 0.5.0. Comments 0.5.0 left out are added by the next publish. See
  [comments](docs/notes/storage-partitioning-and-comments.md#comments).

- **A condition that differs only in how its `AND`s or `OR`s are nested is no longer a change:** `a AND (b AND c)` is `a AND b AND c`. PostgreSQL doesn't always read its
  own printed form back with the same nesting, so after a dump and restore, or with a project `init` wrote, `diff` could report a trigger that compares rows or a
  `CHECK` with a `BETWEEN`, and `publish` made it again. It applies to everything compared as PostgreSQL stores it, such as generated columns, index predicates, policies,
  and views. See [definitions PostgreSQL rewrites](docs/notes/views.md#definitions-postgresql-rewrites).

- **`integer[][]` is `integer[]` in an argument list, as in PostgreSQL:** a `GRANT`, `REVOKE` or `OWNER TO` on `f(integer[][])` did not find the function, and an operator,
  aggregate or cast declared with such a type was reported as removed and added by every `diff`. See [privileges on functions](docs/notes/routine-privileges.md).

- **A `GRANT` to the role that owns the object is no longer reported by every `diff`:** it was never seen as in effect, so `diff --exit-code` always failed and each publish
  ran it again. See [owners](docs/notes/owners.md#granting-to-the-owner).

## [0.5.0] - 2026-12-07

### Commands

- **An identity column of a partitioned table is the partitioned table's alone:** adding one failed when a partition is written as a table of its own
  (`cannot drop identity from a column of a partition`), and `diff` could report the identity on such a partition. See [`NOT NULL`](docs/notes/not-null.md) for the
  partition's own constraint name, which is kept for it too.

- **An `INHERITS` child's own generation expression can be changed** (PostgreSQL 17 and later; on 16 when the parent's changes too): `publish` tried to drop the
  column, which PostgreSQL refuses for one the parent has. See [table inheritance](docs/notes/inheritance.md).

- **A partition's or child's own name for a `NOT NULL` constraint is kept (PostgreSQL 18):** when a column was added as `NOT NULL` to the parent, or made
  `NOT NULL` there, `publish` tried to rename the constraint on the partition, which PostgreSQL refuses. The partition's is now added first, under its name, and
  merged with the parent's. A rename PostgreSQL cannot make is refused before anything runs. See [`NOT NULL`](docs/notes/not-null.md).

- **A column moved from a parent table to its `INHERITS` child keeps the child's values:** `publish` dropped the column from the parent, and PostgreSQL dropped
  it from the child with it, values and all; the next publish added it to the child again, empty. The parent's column is now dropped with `ALTER TABLE ONLY`,
  and then dropped from the other children. See [table inheritance](docs/notes/inheritance.md).

- **A column of an `INHERITS` parent can be renamed, added, and changed whatever the child states for it:** `publish` repeated on the child what PostgreSQL had
  carried down from the parent, and failed: for any rename; for a column added with the child's own default; and, when the child lists the column too, for one
  added, retyped, or given another generation expression. The change is now made once, and the child gets what it states otherwise. See
  [table inheritance](docs/notes/inheritance.md).

- **A `CHECK`, index or statistics expression follows a column's change of type:** PostgreSQL keeps such an expression with casts to the old type (after
  `numeric` to `bigint`, `(total)::numeric >= (0)::numeric`), so `diff` reported it after the publish, and refuses the change when the expression does not fit the
  new type. `publish` now drops each `CHECK`, and each index, exclusion constraint and statistics object with an expression or predicate on the column, first,
  and creates it again after. A change of length or precision alone leaves them. See [dependent objects](docs/notes/dependent-objects.md).

- **A parent table's column can be dropped or retyped when a child's generated column that uses it changes too:** with an `INHERITS` child whose generated
  column the same publish drops, gives another expression, or makes ordinary, `publish` changed the parent's column first, which PostgreSQL refuses while the
  generated column uses it. The generated column now goes first. See [generated columns](docs/notes/generated-columns.md).

- **A parent table's column can change type when a child has its own default for it:** with an `INHERITS` child that states its own default, `publish` changed
  the type on the parent, which PostgreSQL carries to the child, and then on the child too, which it refuses (`cannot alter inherited column`). A default of a
  child or partition that has no cast to the new type (`text` to an enum) also made the change fail when the parent has no default; it is now set aside and
  set again.

- **A virtual generated column can become an ordinary one (PostgreSQL 18):** `publish` wrote `DROP EXPRESSION`, which PostgreSQL does not support for a virtual
  column, so it failed. The column is now made a stored one first and then an ordinary one, so it keeps its values. See
  [generated columns](docs/notes/generated-columns.md).

- **A generated column whose expression changes keeps its indexes and constraints:** `publish` drops such a column and adds it again, and PostgreSQL drops its
  indexes, its `CHECK`, unique and foreign key constraints, its extended statistics, and the privileges granted on it along with it. The publish succeeded
  without them, and the next one had to add them; with a foreign key on the column, it failed. They are now dropped and created again in the same publish. See
  [generated columns](docs/notes/generated-columns.md).

- **A column of a partitioned table can be added, dropped, and renamed:** with any of the table's partitions in the project, `publish` made the change on the
  partitioned table, which PostgreSQL carries to the partitions, and then on each partition too. PostgreSQL refused that (`cannot add column to a
  partition`, or `column "v" of relation "c" does not exist`), nothing applied. The same went for a generated column whose expression changed or that became
  ordinary. The change is now made on the partitioned table alone, and a partition gets only what it states otherwise, such as its own default or comment.
  See [partitioning](docs/notes/storage-partitioning-and-comments.md#partitioning).

- **An attached partition's generated column is read back as generated:** a partition written as a table of its own and attached, with a generated column
  and its columns in another order than its parent's (or a NOT NULL name of its own), was read from the database with that column plain. So `diff` always
  reported it, the next `publish --execute` was refused, and `init` left the expression out.

- **A partition or child table keeps its own default when its parent's changes:** PostgreSQL carries `SET DEFAULT` and `DROP DEFAULT` on a parent down to
  every partition and child, also to one whose default is its own (or which has none, as a partition written as a table and attached can). So after a
  `publish` that changed the parent's default, `diff` reported a change on each of them. `publish` now gives each one its own default back at the end of
  the script, and says why. One that takes its parent's default still does. See
  [partitioning](docs/notes/storage-partitioning-and-comments.md#partitioning).

- **A table is removed while its index's name stays in the project:** when a project removed a table and used the name of one of its indexes for an index of
  another table, or still had the index or a constraint of the removed table (a `build` warning when `schemas` is empty), `publish` dropped the table
  first, and its index with it, and then failed with `index "..." does not exist`, nothing applied. The index or constraint is now dropped before its
  table.

- **A column is dropped together with the generated column that uses it:** when a publish dropped a column (`n`, or `n` replaced by `m`) and also dropped
  the generated column that uses it or changed its expression, `n` was dropped first, and PostgreSQL refused (`cannot drop column n of table t because
  other objects depend on it`; on PostgreSQL 14 the next statement failed instead), nothing applied. The generated column now goes first. A stored
  generated column that becomes an ordinary one no longer holds up the column it uses either: `publish` refused to drop or retype that column in the
  same publish, and now makes the generated column ordinary first, keeping its values. See [generated columns](docs/notes/generated-columns.md).

- **`publish --concurrently` builds an index written inside `CREATE SCHEMA s ...` with `s` first on the search path, and a `COLLATE` there is `s`'s:** the
  last release made `publish` run the objects written inside `CREATE SCHEMA s` with `s` first on the search path, as PostgreSQL creates them, but two
  cases still looked past `s`. An index of such a table that `--concurrently` builds after the commit named a function without a schema, and when `s` and
  the project's `searchPath` both had one, PostgreSQL bound it to the one on the path. And a column's `COLLATE c`, written without a schema, was taken
  to be the collation on the path, so a deployed `s.c` was reported by `diff` as a change (and a changed one as none). Each statement `--concurrently`
  runs after the commit for such an index (the build, a swap, its comment) now runs after `SET search_path TO s, ...`, with the session's path put back
  after it, in the script `publish` prints or writes and in the one it runs; and a column's (and an index key's) `COLLATE` without a schema is `s`'s
  collation when `s` has one.

- **A partition's index attached with `ALTER INDEX ... ATTACH PARTITION` is its own object, deployed as written:** it was folded into the
  partitioned table's index, which was then created whole, so the `pg_dump` form lost a partition index's name unless it differed from the one
  PostgreSQL gives a clone. Now each partition's index keeps its name and is attached to the parent's, renamed or attached in place when the database
  has it, and never dropped on its own. **Behaviour change:** an index `ON ONLY` a partitioned table with the indexes of only some partitions attached
  is now deployed so, and stays invalid, where it was created whole before; `build` and `publish` warn, naming the partitions left without an index.
  Fixed with it: dropping a partition (or a partition index the project no longer names) whose index was attached under a name of its own failed,
  since PostgreSQL refused the separate `DROP INDEX`; `publish --concurrently` built a second index on a partition the project gave an attached index of
  its own; and `init` lost the partition indexes of an index left `ON ONLY`, so the scaffold deployed the parent with none. `build` refuses an attach
  PostgreSQL would refuse (an index not equivalent to the parent's, on a table that is not its partition, naming an index the project does not declare,
  or a second index of one partition), and `publish` refuses moving an attached index to another parent while its old parent stays. A parent the database left invalid after its
  uncovered partition was dropped or detached is validated in place. See [partitioning](docs/notes/storage-partitioning-and-comments.md#partitioning).

- **`publish` no longer leaves a partitioned table's index invalid when a partition has its own equivalent index:** with an index on the whole tree,
  and a partition with an index of its own on the same columns attached to nothing (an extra index on a leaf, or one `ON ONLY` a sub-partitioned
  partition, as `init` scaffolds from such a database), `publish` created the partition's index first, so PostgreSQL's `CREATE INDEX` on the
  partitioned table took it over as its own: the parent's index was left invalid and the partitions below it without an index, and `diff` reported
  both as changed. The parent's index is now created first, and PostgreSQL makes its own index on each partition. A partition's index the database
  already has is dropped before a parent index the publish creates and created again after it (under `--concurrently`, built again
  concurrently after the commit), and the script says why. See
  [partitioning](docs/notes/storage-partitioning-and-comments.md#partitioning).

- **`publish` attaches a partition's indexes to the right parent when two of the table's indexes differ only in key order:** with two indexes on a
  partitioned table that are the same but for `ASC`/`DESC` (or `NULLS FIRST`/`LAST`), each with an index of its own on a partition attached to it,
  `publish` created the partition's indexes first and let each parent's `CREATE INDEX` take one over. PostgreSQL does not compare key order when it
  does, so it could take the other's: the database then differed from the project, and `diff` reported the indexes and their tables as changed every
  time. Such indexes are now created `ON ONLY` the table, each partition's index is attached to its parent by name, and a partition without one of the
  project's gets an index PostgreSQL names, attached to it. A tree the database already has attached the wrong way is built again (both parent indexes
  dropped and created so), where `publish` refused it before; the script says why. See
  [partitioning](docs/notes/storage-partitioning-and-comments.md#partitioning).

- **`init` keeps a partition index's own settings when it has the name PostgreSQL gives a clone:** a partition's index attached to the partitioned
  table's index, under the name PostgreSQL gives the clone it would make there, was taken for that clone and left out of the scaffold, so its own
  storage parameters (as in GitLab's `fastupdate=false` GIN indexes) or its comment were lost, and a publish of the scaffold made it without them. Such
  an index is now taken for a clone only when it has nothing a clone would not (its storage parameters are the parent's, and it has no comment and no
  `CLUSTER` or replica identity mark); otherwise `init` writes it with its `ALTER INDEX ... ATTACH PARTITION`, and `diff` compares it. See
  [partitioning](docs/notes/storage-partitioning-and-comments.md#partitioning).

- **A column written `NULL` in a primary key no longer makes every publish after the first fail:** PostgreSQL accepts `l integer NULL` beside a
  table-level `PRIMARY KEY (s, l)` (or a later `ALTER TABLE ... ADD PRIMARY KEY`) and makes the column `NOT NULL` all the same, as listmonk's schema
  does, but pgproj kept it nullable. The first `publish` worked; after that `diff` reported the column changed every time, and every `publish` planned
  `ALTER COLUMN ... DROP NOT NULL`, which PostgreSQL refuses for a key column, so nothing could be published again. A column in the primary key is now
  `NOT NULL`, written `NULL` or not. See [`NOT NULL`](docs/notes/not-null.md).

- **A `GRANT` or `REVOKE` that names a function or procedure without its argument types is applied to that routine:** PostgreSQL accepts `GRANT EXECUTE
  ON FUNCTION app.hook TO r` when `app.hook` is the schema's only routine of that name, as Supabase's examples write it, but pgproj took it to mean
  `app.hook()`, the routine with no arguments. `build` said nothing, and `publish` granted on a function that does not exist and failed (`42883`), or
  planned a `REVOKE ... FROM PUBLIC` of a privilege the function never had. Such a name now means the schema's one function (aggregate) or procedure of that
  kind and name, wherever the project declares it: `ON FUNCTION` looks among functions and aggregates, `ON PROCEDURE` among procedures. As in PostgreSQL,
  `build` refuses the statement when two routines of that kind have the name, or when only one of the other kind has it; a routine the project does not
  declare is a warning, asking for its argument types. See
  [privileges on functions and procedures](docs/notes/routine-privileges.md#naming-the-routine-without-its-argument-types).

- **`COMMENT ON FUNCTION` and `COMMENT ON PROCEDURE` go on the routine PostgreSQL picks:** a comment named a routine loosely: written without an argument
  list when two functions have the name, with argument types no function has, or with empty parentheses (`app.g()`), it went on another routine of that
  name, where PostgreSQL refuses each of them; a comment in a file read before its routine's was lost; and one naming a routine the project does not declare
  was dropped without a word. Now the comment is on the routine with the types written (`f()` is the one with no arguments), or, without an argument list,
  the schema's one routine of that kind and name, wherever it is declared. As in PostgreSQL, `build` refuses a name that is not unique, or one that only a
  routine of the other kind has; a routine the project does not declare is a warning. See
  [comments](docs/notes/storage-partitioning-and-comments.md#comments).

- **A comment on an aggregate is deployed and compared:** `COMMENT ON AGGREGATE`, and `COMMENT ON FUNCTION` naming an aggregate, were warned about and
  ignored, and an aggregate's comment was never read from the database, so `init` lost it and a `publish` that dropped and created the aggregate again
  removed it. Now the comment is compared as a function's is and changed in place with `COMMENT ON AGGREGATE`, without dropping the aggregate. It comes
  back when the aggregate is created again, and `init` writes it. The aggregate is found as PostgreSQL finds it: `(*)` is the one with no arguments, and an
  ordered-set aggregate's types may be written with `ORDER BY` or flattened. A comment the project does not state is cleared, as a function's is. See
  [aggregates](docs/notes/aggregates.md#comments).

- **`GRANT`, `REVOKE` and `COMMENT ON ROUTINE`, and `GRANT ... ON ALL PROCEDURES|ROUTINES IN SCHEMA`, are read:** each was warned about and ignored, so
  the grant was not deployed and `diff` reported the privilege in the database as one to revoke; `REVOKE ... ON ROUTINE ... FROM PUBLIC` left `PUBLIC` its
  `EXECUTE`; and the comment was lost. Now `ON ROUTINE` is read as the statement written for the routine's kind (`ON FUNCTION` for a function or an
  aggregate, `ON PROCEDURE` for a procedure). It is deployed in that form, and `diff` sees no change between the spellings. Without an argument list the name
  must be unique among all three kinds, as in PostgreSQL, so a function and a procedure of one name make it a `build` error. `ON ALL PROCEDURES IN SCHEMA`
  covers the schema's procedures and `ON ALL ROUTINES IN SCHEMA` its functions, aggregates and procedures, as in PostgreSQL; each is written after the
  routines it covers. `REVOKE ... ON ALL ... IN SCHEMA` is still not read. See [routine privileges](docs/notes/routine-privileges.md#on-routine).

## [0.4.0] - 2026-12-05

### Installing

- **pgproj runs on .NET 11:** the self-contained builds (the installers, archives, and Linux packages) now carry the .NET 11 runtime, which needs an
  x86-64-v2 processor on x64 (one with SSE4.2 and POPCNT) and, on Windows on Arm, one with LSE. The .NET tool and the `PgProj.Engine` library now carry
  a build for .NET 10 and one for .NET 11, so they install and run on either.

### Library

- **`PgProj.Engine` targets .NET 10 and .NET 11,** and depends on Npgsql 11.0.0, which runs on both. A program that references Npgsql 10 itself must
  move to Npgsql 11 (restore reports a downgrade, NU1605, otherwise); see Npgsql's
  [breaking changes](https://www.npgsql.org/doc/release-notes/11.0.html#breaking-changes). Npgsql 11 also brings Microsoft.Extensions.*.Abstractions
  11.0.0.
- **A trigger's and a policy's key carry their kind:** `ChangeRecord.NodeId` and `ISemanticNode.Key` of a trigger are `trigger:schema.table.name`, and
  of a policy `policy:schema.table.name` (they were `schema.table.name`, which a constraint of the same table and name has too).
  `DatabaseModel.CreateTriggerKey` and `CreatePolicyKey` make them, and `DatabaseModel.ShownKey` gives the name as before. The keys of
  `DatabaseModel.Triggers` and `DatabaseModel.Policies`, and `PublishItem.NodeId` of a trigger or a policy in a publish plan (its items, and its blocked
  and destructive items), carry the prefix too. What pgproj prints and `diff --format json` writes still name them `schema.table.name`.
- **A name with a dot or a double quote in it, or white space at either end, is quoted in a key:** `ChangeRecord.NodeId`, `ISemanticNode.Key`,
  `PublishItem.NodeId`, and the `id` that `diff --format json` writes give table `c` of schema `a.b` as `"a.b".c`, table `b.c` of schema `a` as
  `a."b.c"`, and table ` t` as `public." t"` (they were `a.b.c` for the first two, and `public.t` for the third, as for table `t`). A part is quoted
  with `SqlIdentifiers.Quote`; every other name, mixed case and inner spaces included (`Sales.Orders`, `public.my table`), keeps the key it had.
  `SqlIdentifiers.KeyPart`, `JoinKey`, `SplitKey`, and `TrySplitLastKeyPart` build and split such keys.
- **A new status, `Locked`, on every result of a call that reads a database** (`BuildStatus`, `CompareStatus`, `PublishStatus`, `InitStatus`, and
  `DocumentStatus`): the read waited out its lock timeout behind a table another session holds, and nothing was built, compared, planned, scaffolded, or
  documented; `Message` names the tables. Such a run used to end in an exception. A program that switches over a status should handle the new value
  (`locked` in `ToJson`).

### Commands

- **Names with dots or with spaces at either end are told apart:** `pgproj` joined an object's names with dots and trimmed them, so `"a.b".c` (table
  `c` in schema `a.b`) and `a."b.c"` (table `b.c` in schema `a`) were one object, as were two constraints or indexes named that way, and `" t"` was
  `t`: one of the two was lost or compared with the other, and renaming a table from `"t "` to `t` was no change at all. An index on a
  table named `"x.y"` warned of a missing table, and `INHERIT` of a parent in schema `"a.b"` named the wrong table. Each is now its own object:
  the rename is a drop and a create that `publish` refuses without `--allow-destructive`, and such a project deploys, reads back with no change, and
  goes through `init`. `diff` and `--format json` show the odd name in double quotes (`"a.b".c`, `public." t"`); every other name is shown as before.
  A routine or a type with a dot in its name is still not supported. See [Identifiers](docs/notes/identifiers.md).

- **A child table's own generated column over a plain parent column is read back on PostgreSQL 14 and 15:** those versions let a child make a column generated (`b int GENERATED ALWAYS AS (a * 2) STORED ... INHERITS (parent)`) when the parent's column is plain. `pgproj` read such a column as if it only repeated a parent's expression, so `init` scaffolded it as a plain column, and a project that stated it showed `Generated: 'False' -> 'True'` on every `diff`. It is now read, compared, and scaffolded as the child's own. A child that inherits a generated parent column is unchanged.
- **An index written `CREATE INDEX ... ON ONLY` a partitioned table is published `ON ONLY`:** `publish` left the `ONLY` out, so PostgreSQL built
  the index on every partition at once, a long build that blocks writes on a large table, which the project did not ask for. The index is now made on
  the parent alone, as written, and stays `INVALID` until you attach each partition's index to it; `diff` does not report that, and once every
  partition's index is attached the whole index still satisfies the project. `init` writes `ON ONLY` for an index that is invalid because some
  partition's index is not attached. A project that states the index without `ONLY` against one built `ON ONLY` is a change (`ON ONLY: 'True' ->
  'False'`), and `publish` rebuilds it on every partition. `ALTER INDEX ... ATTACH PARTITION` in the project, as `pg_dump` writes it, still makes
  the parent's index whole. Under `--concurrently` such an index is created in the transaction (PostgreSQL refuses `CONCURRENTLY` for it, and it
  builds nothing), and `publish` no longer warns that it blocks writes. See [partitioning](docs/notes/storage-partitioning-and-comments.md#partitioning).
- **`init` keeps an index created `ON ONLY` a partitioned table:** such an index is `INVALID` until every partition's index is attached, which is normal, but `init` left it out as if a failed `CREATE INDEX CONCURRENTLY` had left it, and a `diff` of the new project then reported it as removed. `init` now keeps it, `diff` and `publish` take it for finished, and the warning about an index left out says it is about an index of a plain table.
- **Reading a source database no longer blocks changes to it for the whole read:** `diff`, `publish`, and `build` with `--source-connection` (and the
  library's requests with a `SourceConnectionString`) read the source in one transaction, and every table lock that reading took (from the server functions that print a view, a trigger, a rule, ...) was held
  until the read ended, so an `ALTER TABLE` on the source, and every query queued behind it, waited for the whole read. The source is still read as one
  consistent state, a snapshot one connection exports, but each kind of object is now read in a short transaction of its own on a second connection, so a
  lock lasts that step only (well under a second on a database of 2,000 tables). The read opens two connections to the source instead of one. See
  [Reading the database](docs/notes/locks.md#reading-the-database).
- **A source database that changes while it is read is detected:** `diff`, `publish`, and `build` with `--source-connection` (and the library's requests with
  a `SourceConnectionString`) read the source as of one moment, but the server functions that print a view, a trigger, a rule, or an index read it as it is
  now, so an object dropped or altered on the source in the middle of the read could be described as it now is beside the rest as it was, or fail the read with
  an obscure server error (`could not open relation with OID ...`). `pgproj` now compares a fingerprint of the source's schema when the read begins with one
  when it ends, and a source that changed stops the run with "the source database changed while it was read, so what was read could mix two states of it. Run
  it again." (status `ConnectionFailed`, exit code `1`; nothing is compared, written, or changed). A read that failed with a server error while the source
  changed says the same. `ANALYZE`, `VACUUM`, autovacuum, and other sessions' temporary tables are not a change; a `GRANT`, `TRUNCATE`, `VACUUM FULL`, `CLUSTER`,
  or `REINDEX` on the source during the read is (run it again). The check takes about 20 ms twice, on a read of several seconds. See
  [A source that changes while it is read](docs/notes/locks.md#a-source-that-changes-while-it-is-read).
- **`publish --execute` runs every deploy script `build` accepts:** it runs the script one statement at a time, and three valid pre- or post-deploy
  scripts were cut in the wrong place, so a fragment reached the server and the publish rolled back: a block comment holding another (PostgreSQL nests
  them), a dollar-quoted body whose tag has a non-ASCII letter (`$é$`), and a script or `:r`-included file whose last statement had no `;`, which ran
  into the statement after it. Statements now end where PostgreSQL ends them, and the end of a script or included file ends its last statement, as in
  psql; pgproj adds the `;` in the deployment script. `publish --comments-only` also sets a comment whose text holds `$pgproj_comments_only$`, which
  ended the `DO` block it runs in.
- **Errors give the right position:** a syntax error in a tenant's deploy script, after a use of `:'tenant_schema'` or `:"tenant_schema"` on its line,
  was reported at a column off by the difference in length between the variable and the stand-in schema's name. An error in `pgproj.json` gave the
  JSON reader's position, a line counted from 0 and a column in bytes (`LineNumber: 2 | BytePositionInLine: 2`); it now reads `contains invalid JSON at
  line 3, column 3: ...`, and a value of the wrong kind is named by its setting (`the value of 'excludeGrants' is not true or false.`) rather than by a
  .NET type. And the error `diff`, `publish`, or `init` gives for an object it cannot parse quoted the wrong line when an emoji or another character
  outside the Basic Multilingual Plane came before the error.
- **Quoted names and strings no longer cause a rebuild on every publish:** when it read a database, pgproj put a unique or primary key constraint's
  `WITH (fillfactor=...)` inside a quoted column name holding a word such as ` DEFERRABLE` (`UNIQUE ("a DEFERRABLE")`), and qualified a trigger's
  function inside a string argument that looked like the call (`EXECUTE FUNCTION audit('EXECUTE FUNCTION x(')`), leaving the real call as it was.
  `diff` reported the constraint or trigger changed after every `publish`, which rebuilt it. `publish --concurrently` changed a string holding
  `CREATE INDEX ` in the predicate of a new partition's index. And the check for the roles a pre-deploy script creates took a `--` or `/*` inside a
  string for a comment, missing a `CREATE ROLE` after it on the line, and read past the end of a nested block comment. These now read the SQL with
  PostgreSQL's own lexer.
- **A policy for `current_user` is refused instead of being deployed to PUBLIC:** a row-level security policy written `TO current_user`, `TO
  current_role` or `TO session_user` was deployed with no role, which PostgreSQL takes as `TO PUBLIC`, so it applied to every role, without a warning.
  In a list such as `TO app_reader, current_user` the keyword was dropped, and where the database had the policy for a named role, `publish` replaced
  it with one for every role. `build` now fails with an error on the word, `The policy own_rows on app.orders is for current_user, which names whoever
  runs publish, not a fixed role, so pgproj refuses it; name the role instead (TO role_name).`, and `diff` and `publish` stop before reading or
  changing the database. Write the role's name, `TO app_user`.
- **A constraint, a trigger, and a policy of one table may share a name:** PostgreSQL gives each kind its own namespace, but `build`, `diff`, and
  `publish` stopped with "An item with the same key has already been added" on a project, or a database, where two of them had one name. They are
  now created, compared, read back, and scaffolded by `init` each on its own.
- **Objects whose names differ only in letter case are told apart everywhere:** `tab` and `"Tab"` are two objects, and one that used the other (a
  column of the other table's row type, a function calling the other) made `build`, `diff`, and `publish` fail with a dependency cycle that does not
  exist. A real cycle among such names was reported for only one of them. And of two objects named alike that `publish` drops and creates again (two
  indexes `ix` and `"IX"` on a materialized view being changed), only one was created again: the other was lost with the view.
- **`GRANT ... ON ALL FUNCTIONS IN SCHEMA` now covers the schema's aggregates,** as it does in PostgreSQL (procedures it does not cover). pgproj had applied
  it to functions only, so what it knew of who may run an aggregate differed from the database's. A grant on an aggregate is now read from the database
  too, so after `publish` the aggregate has the grant, `diff` reports no change, and a second `publish` does nothing; the grant is written after the
  aggregates it covers. `ON ALL PROCEDURES` and `ON ALL ROUTINES` are still not read, and a warning says so.
- **An aggregate's privileges are read back from the database in full:** a `REVOKE ... FROM PUBLIC` on an aggregate (`REVOKE ALL ON FUNCTION app.ag(int) FROM
  PUBLIC`) was not read, so `diff` reported it on every run, and `publish` wrote it again every time and refused without `--allow-destructive`. It is now
  read, as a function's is: a project that states it converges (`diff` reports nothing, a second `publish` does nothing), and the warning `publish` gives when
  it would give `PUBLIC` privileges back, or a grant to `PUBLIC` on an existing aggregate, names the aggregate. A revoke on an aggregate that `publish` creates
  or drops and creates again still needs no `--allow-destructive`; on one that exists it does, as for a function. `init` writes an aggregate's grants and
  its revoke in the aggregate's own file, after `CREATE AGGREGATE`, and with `excludeGrants` an aggregate that is dropped and created again gets back the
  privileges the database had on it.
- **A default that names a type whose name differs only in letter case no longer loses its dependency:** a column of `mood` whose default is
  `'a'::"Mood"::text::mood` (with a type `"Mood"` beside `mood`) was created before `"Mood"`, so `publish` failed with `type "Mood" does not exist`.
  The table now depends on every type its columns' defaults name, and the references of an object, the columns of an index or a comment, an inheritance
  chain, an operator's search path and the other places that matched object names without regard to case now tell `t` and `"T"` apart.
- **Two enum types, or two composite types, whose names differ only in letter case can be rebuilt in one publish:** with `mood` and `"Mood"` both
  losing or reordering a label while columns use them (or `addr` and `"Addr"` both retyping a field), the script renamed one type twice, created the
  other while it still existed, and never moved the other's columns, so `publish --execute` failed and rolled back. Each type is now rebuilt under its
  own columns. (Publishing the two changes one after the other was the workaround.)
- **Multirange types, a base type's support functions, and the `schemas` setting tell names that differ only in letter case apart:** a column of
  `fr_multirange` was tied to the range type `"FR"` as well as `fr` when both exist, so its table could be created before its range type and `publish`
  failed with "type does not exist". When a base type is dropped, a function named like one of its support functions in another case (`"MYTYPE_IN"`
  against `mytype_in`) was not dropped even though the project removed it, and every later `diff` reported it again. And with `schemas: ["app"]`, a
  missing object in `"App"` was an error, not the warning given for a schema outside the list.
- **A text search configuration named in a quoted literal is created before what uses it:** `to_tsvector('public."Cfg"', body)` (with or without
  `::regconfig`) in a column default, a generated column, an index, or a view gave no dependency on the configuration `"Cfg"`, so the table or index could be
  created first and `publish` failed with "text search configuration does not exist". The literal is now read as PostgreSQL reads it: an unquoted part folds
  to lower case (`'public.Cfg'` is `public.cfg`), a quoted part keeps its case, and the name is matched exactly, so a configuration whose name differs only in
  letter case is no longer tied by mistake. A name without a schema is found along the `searchPath`. (Writing the name in lower case without quotes, or
  creating the configuration in a pre-deploy script, was the workaround.)
- **A sequence `OWNED BY` a column written without its schema is tied to its table:** `ALTER SEQUENCE s OWNED BY t.id` or `OWNED BY "T".id` did not make the
  sequence part of its table's order (only `OWNED BY public."T".id` did), so pgproj's ordering did not know the sequence belongs to the table. No failed
  `publish` was found from this. The owner is now the table the `searchPath` finds, whichever way it is written, and the names compare exactly, so `t`
  and `"T"` are told apart. (Writing the owner with its schema was the workaround.)
- **A sequence that is not on the search path is reported by `build`:** `DEFAULT nextval('q')`, where `q` is in a schema that is not on the project's
  `searchPath` (or nowhere in the project), passed `build` and the publish plan, and `publish --execute` failed with "relation "q" does not exist" and
  rolled back. A sequence named in `nextval`, `currval` or `setval`, or a relation named by a `'q'::regclass` literal, that PostgreSQL cannot find, is now
  "references missing sequence" (or "missing relation"): found as PostgreSQL finds it, a qualified name in its schema and an unqualified one on the search
  path (not in the object's own schema, unless the object is written inside `CREATE SCHEMA` that schema), and reported as any missing reference is: a warning, or an error when the project lists its `schemas`, unless the
  name is qualified to a schema outside them. A serial or identity column's own sequence is never reported. Writing `nextval('s.q')` or adding `s` to
  `searchPath` fixes it.
- **A trigger, event trigger, rule or policy that calls a function the project does not declare is reported by `build`:** a mistyped or forgotten trigger
  function (`EXECUTE FUNCTION missing_fn()`) passed `build` and the publish plan, and failed only when the script ran ("function ... does not exist"), which
  rolled the publish back. A trigger's function and `WHEN` condition, an event trigger's function, a rule's query and a policy's expressions are now held to
  the rule a view or a column default already follows: a project function, an aggregate and a PostgreSQL built-in are fine; any other call is "references
  missing function", a warning, or an error when the project lists its `schemas` and declares no extension (a function an extension provides, such as
  `moddatetime`, stays a warning when the project declares an extension).
- **An object that uses a project cast is created after it:** pgproj never ordered a `CREATE CAST` against what uses it, so a fresh `publish` could create
  a view, `CHECK`, index, column default, function body, policy, trigger condition or domain that casts with it (`id::app.mood` with
  `CREATE CAST (int AS app.mood) ...`) before the cast existed, and fail. Whatever casts to a type is now created after every project cast to that type, and
  so after the cast's function, and dropped before it.
- **An object is created after the operators, types, collations and other objects its clauses use:** pgproj did not look inside several clauses when
  it ordered a publish: an operator or aggregate in a policy, a trigger's `WHEN` or a procedure body; an operator in a generated column, a partition key or
  an exclusion constraint's `WHERE`; a cast to a project type in a column default, a generated column, a partition key, or a domain's `CHECK` or
  `DEFAULT`; a collation in an exclusion constraint's `WHERE`, a partition key expression or a domain's `DEFAULT`; and a text search configuration in a
  `CHECK`, a domain's `CHECK` or `DEFAULT`, a statistics expression, a rule's `WHERE` or a partition key. A fresh `publish` could create the object
  first and fail, and removing both could drop the used object first. These clauses are now read, so the object is created after what it uses and
  dropped before it. Others that were ordered only because of the order pgproj creates kinds in (a `CHECK`, index, policy or trigger `WHEN` that casts to
  a type; a policy that reads another table in a subquery; a procedure's tables, types and functions) now have their dependency too.
- **Grants on an aggregate come after it, and come back when it is recreated:** `GRANT ... ON FUNCTION app.ag(int)` and `REVOKE ALL ON FUNCTION
  app.ag(int) FROM PUBLIC` on an aggregate were tied to no object, so a fresh `publish` wrote them before `CREATE AGGREGATE` and failed, and an aggregate
  dropped and created again (a changed `INITCOND`, say) did not get them back: every role could run it again. They are now written after the aggregate and
  again when it is recreated, and a revoke from `PUBLIC` on an aggregate the same `publish` creates no longer needs `--allow-destructive`.
- **An object is created after what it names in a `nextval('s')` or a `::regclass` literal:** `nextval('s')` from another schema, naming a
  sequence in `public` (or another schema on the `searchPath`), was not followed, nor were `'app.t'::regclass` naming a table or view, `::regtype`,
  `::regproc` and `::regprocedure` literals, or such a literal in a generated column. A fresh `publish` could create the object first and fail with
  `relation "s" does not exist` and the like, and removing both could drop the named object first. These names are now found as PostgreSQL finds
  them, and the object is created after what they name and dropped before it; `::regoperator`, `::regcollation` and `::regdictionary` literals, and
  `CAST('x' AS regclass)` and `regclass 'x'`, are read too.
- **A routine is created after what its parameters' defaults name:** a `DEFAULT` that calls another function (`x int DEFAULT app.f1(1)`), casts to
  a project type, or names a sequence, collation, operator or text search configuration gave the function or procedure no dependency on it. A fresh
  `publish` could create the routine first and fail, and removing both could drop the named object first, which PostgreSQL refuses. PostgreSQL
  resolves a parameter's default when the routine is created, whatever its language, so the routine is now created after what the default names and
  dropped before it.
- **A view that `publish` rebuilds keeps its triggers, rules, indexes and statistics:** a view dropped and created again around a change to a column it
  reads, or because its own columns change, lost its `INSTEAD OF` triggers and its rules, since PostgreSQL drops them with the view, so writes through
  it failed and a `DO INSTEAD NOTHING` rule stopped blocking; a materialized view rebuilt around a column change lost its indexes (and
  `REFRESH ... CONCURRENTLY` failed), and any rebuilt materialized view lost its extended statistics. Each one is now dropped first and created again
  after the view, with its comment and owner. A materialized view whose only change is its column comments, storage, tablespace or access method no
  longer drops and recreates its indexes.
- **A primary key or unique constraint that a foreign key references can be changed:** a change that drops and adds the key again (`INCLUDE`
  columns, `NULLS NOT DISTINCT`), or a unique index the same way, made `publish --execute` stop with "cannot drop constraint ... because other objects
  depend on it" and roll back. The foreign keys that reference it are now dropped first and added again after it, as the project writes them, with
  their options and comment. Adding one back validates its rows again. A table whose internal triggers the project disables has them disabled again
  after a foreign key on it is added or added again, which before was left enabled.
- **A collation or text search dictionary or configuration with a stated owner can be changed:** with an `ALTER ... OWNER TO` in the project, a
  change that needs the object dropped and created again (a collation's locale or determinism, a dictionary's template, a configuration's parser) was
  refused, `publish` naming the object's own owner as something that used it. The object is now dropped and created, and given its owner and comment
  again.
- **A publication row filter with an `IN` list deploys as written:** `CREATE PUBLICATION p FOR TABLE t WHERE (x > 0 AND x IN (1, 2) AND (a / 2::numeric) > 0)`
  was deployed as `x = 1, 2`, which PostgreSQL rejects with a syntax error (42601). pgproj could not find the filter's own text because of the `IN`
  list, so it rebuilt the filter, and rebuilt the list wrongly. The text is found again, and the rebuilt form, which a warning still names, now reads back
  as the same expression for `IN`, `NOT IN`, `BETWEEN` (and `SYMMETRIC`), `LIKE`, `ILIKE`, `SIMILAR TO` (with `ESCAPE`), `IS [NOT] DISTINCT FROM`,
  `ANY`/`ALL`, row comparisons, `CASE`, `COALESCE`, `NULLIF`, `GREATEST`/`LEAST`, array constructors and subscripts, `COLLATE`, `IS TRUE`/`IS UNKNOWN`,
  `count(*)`, `current_user` and its kin, and casts with a size or an array (`a::varchar(10)`, `a::text[]`); it also keeps the parentheses that
  `AND`/`OR`/`NOT` and arithmetic need (`a AND (b OR c)` was rebuilt as `a AND b OR c`). This covered a routine parameter's default, an exclusion
  constraint's or statistics' expression, and a domain's `CHECK` as well, whenever their text had to be rebuilt.
- **`CREATE COLLATION ... FROM` is modeled:** `CREATE COLLATION app.ci FROM "C"` was left out of the project with a warning, so a later `publish` failed
  on a column or index that used it. The copy is read, deployed as written after its source (a project collation, or a copy of one), and compared by the
  settings PostgreSQL copies and stores: its provider, locale, determinism, and rules. A source the project does not declare (`"C"`, `"POSIX"`, an ICU
  or operating-system collation, `pg_c_utf8`) is read from the server that `diff` and `publish` compare with, so `FROM "C"` is the same as
  `(PROVIDER = libc, LOCALE = 'C')` and converges. `FROM "default"` is an error, as PostgreSQL refuses it.
- **A partition key column with capital letters is published quoted:** `CREATE TABLE public.p ("Code" int) PARTITION BY LIST ("Code")` was published as
  `PARTITION BY LIST (Code)`, which PostgreSQL folds to lower case: `publish` failed with "column code does not exist", or partitioned the table by another column
  of that name. A key column is now written with the quotes its name needs (capitals, spaces, or a reserved word such as `"order"`), in a table's key and in
  a sub-partitioned partition's.
- **A routine parameter's default that PostgreSQL rewrites converges:** a `DEFAULT` such as `to_tsvector('app.cfg', 'a')`, which PostgreSQL prints as
  `to_tsvector('app.cfg'::regconfig, 'a'::text)`, or `lower('X' || 'Y')`, printed with an extra pair of parentheses, made `diff` report the function or
  procedure changed after every `publish`, and `publish` replace it again. The defaults are now compared as the server renders them, both sides through a
  temporary function in a transaction that is always rolled back; another default is still a change.
- **An exclusion constraint's `WHERE`, a publication's row filter, and extended statistics expressions converge:** they were compared with what
  PostgreSQL prints for them in a form that missed some of its rewrites, so `diff` reported them changed after every `publish`, and `publish` dropped and
  created them again: an exclusion constraint's `WHERE (status = 'live')` (compared as written, so even `WHERE (a>0)` against `a > 0` was a change), its
  `COLLATE`, its element `(lower(code))` on a `char` column or `(amount * -1.5)`; a row filter on a `char` or `date` column, or with `SIMILAR TO`; and a
  statistics expression with a negative number or a function on a `char` column. Each is now compared as the server renders it, the project's on a
  temporary copy of the table (for a row filter, a scratch table and publication), in a transaction that is always rolled back; when it cannot be rendered,
  by its parsed form. Another expression is still a change.
- **A partition key written as an expression converges:** `PARTITION BY LIST ((lower(name)))`, `RANGE (date_trunc('month', ts))`, `LIST ((id+1))`, or a
  key that uses an operator or a text search configuration was compared as written against what PostgreSQL prints, so `diff` reported the key changed
  after every `publish`, and every later `publish --execute` was refused for a partition key change. The project's key is now compared as the server
  renders it (on a temporary copy of the table, in a transaction that is always rolled back), or by its parsed form when it cannot be rendered. Another
  expression is still a change.
- **A column a generated column uses is refused before anything runs when both change type:** PostgreSQL cannot change the type of a column a
  generated column uses. `publish` refused that before running anything when only the column changed type, but when the generated column changed type
  too (`n integer` to `n bigint` under `g integer` to `g bigint GENERATED ALWAYS AS (n * 2) STORED`) it went ahead and failed on the server with
  `cannot alter type of a column used by a generated column`, nothing applied. It is now refused the same way, naming the generated column. A
  generated column whose expression changes in the same publish was meant to be out of the way, since it is dropped and added again, but it was dropped
  after the column it uses was retyped, so that publish failed on the server too; it is now dropped first and added again after
  ([generated columns](docs/notes/generated-columns.md)).
- **A column moved from one composite type to another is published:** `publish` wrote `ALTER COLUMN ... TYPE address USING "home"::address`, and
  PostgreSQL has no cast between two composite types, so the publish failed and rolled back. The value is now rebuilt by field name, as a composite
  type's rebuild does: `USING CASE WHEN "home"::text IS NULL THEN NULL ELSE ROW(("home")."zip", ("home")."street", NULL)::text::address END`, each of
  the new type's fields taken from the old field of its name (null when there is none) and read back through text, so reordered fields keep their
  values and a value that does not fit stops the publish with nothing applied. A field the new type lacks is dropped, so the move waits for
  `--allow-destructive`, as any type change does. A null column stays null and a row of nulls stays one; a domain over a composite type, an array of
  composites (through its text, or a function made for the move when the fields do not line up), and a nested composite field of another type are
  moved the same way. A nested array of composites whose fields do not line up is refused before anything runs, naming the field. A column moved off a
  composite type the same publish rebuilds goes straight to its new type, and a rebuilt type's field moved to another composite type is now rebuilt by
  name too, where it was read by position ([composite types](docs/notes/composite-types.md#moving-a-column-to-another-composite-type)).
- **An enum's rebuild is no longer stopped by a column the same publish drops:** when an enum type loses a label and the same publish drops a column of
  that type, the column was moved onto the rebuilt enum first, so a row holding the removed label stopped the publish (`the column ... holds a label the
  enum type ... no longer has`), although the column was going away. Such a column is now dropped during the rebuild, before the old type, and not
  moved; dropping it still needs `--allow-destructive`. A column the project renames is still moved, and its default set again
  ([enum types](docs/notes/enum-types.md#rebuilding-a-type-under-its-columns)).
- **An enum's rebuild leaves alone a column whose default only names the enum:** when an enum type loses or reorders a label, `publish` rebuilds it under
  the columns that use it, and a column of another type whose default names the enum (`note text DEFAULT 'sad'::mood`) was taken for one of them: it was
  moved onto the rebuilt enum, so a row holding any other text stopped the publish. When only such a default used the enum, the type was dropped and
  created again instead, which PostgreSQL refused (`cannot drop type mood because other objects depend on it`). Such a column now keeps its type and its
  rows, and only its default is dropped before the rebuild and set again after it. A composite type rebuilt because a field changes type (or one only such
  a default uses) is fixed the same way ([enum types](docs/notes/enum-types.md#rebuilding-a-type-under-its-columns),
  [composite types](docs/notes/composite-types.md)).
- **A column whose default cannot follow its new type is retyped:** PostgreSQL converts a column's default to the column's new type when the type
  changes, and refuses the change when it has no automatic cast for it, so a column moved from `text DEFAULT 'happy'` to an enum `mood DEFAULT 'happy'`
  failed with `default for column "c" cannot be cast automatically to type mood` and the publish rolled back. Whenever a column's type changes and the
  database's column has a default, `publish` now drops the default before the type change and sets the project's after it (none, when the project's
  column has none). A default that was unchanged is set again, and a second publish changes nothing. A serial or identity column, a domain's own
  default, and a column with no default are not touched ([dependent objects](docs/notes/dependent-objects.md#a-columns-default)).
- **A column moved from one enum type to another is published:** `publish` wrote `ALTER COLUMN ... TYPE feeling USING "c"::feeling`, and PostgreSQL has
  no cast from one enum type to another, so the publish failed with `cannot cast type mood to feeling` and rolled back. The column now moves through its
  text (`USING "c"::text::feeling`, `"c"::text[]::feeling[]` for an array), also when either side is a domain over an enum, and its default is dropped
  before the move and set again after. It is still a type change behind `--allow-destructive`, and a row holding a label the new type lacks stops the
  publish with nothing applied. A move from one range type to another (`int4range` to `int8range`, a multirange to another) failed the same way and is
  fixed the same way. A column moved off an enum type that the same publish rebuilds (one that loses a label) now goes straight to its new type, so a row
  holding the dropped label no longer stops the publish. A move between two composite types does not go through text, where the fields would be
  matched by position; it is rebuilt by field name (below) ([enum types](docs/notes/enum-types.md#moving-a-column-to-another-enum-type)).
- **A column moved to a type that only case or quoting sets apart is retyped:** a column's type was compared with letter case ignored, so moving it
  from `"Mood"` to `mood`, from `"S".m` to `s.m`, from `"Mood"[]` to `mood[]`, or from your own `"Text"` or `"Integer"` to the built-in `text` or
  `integer` showed no change in `diff`, and `publish` left the column on the old type (or, with `NOT NULL` added at the same time, made only that change).
  Such a move is now a change, deployed with `ALTER COLUMN ... TYPE` (it can lose data, so it waits for `--allow-destructive` like any other type
  change), and its reason quotes the names (`type changed ("Mood" -> mood)`). The built-in spellings (`integer` and `int4`, `varchar` and
  `character varying`, `timestamptz` and `timestamp with time zone`) are still one type, in any letter case, when they are written unquoted.
- **A cast to `numeric` that changes the result is a change:** an integer constant cast to `numeric` was taken for the bare constant everywhere, so
  `(a / 2::numeric)` (which divides as `numeric`) and `(a / 2)` (which divides integers) were one expression in extended statistics, a publication's
  row filter, and wherever else an expression was compared without the server's rendering of it, and the change was never deployed. The cast is now
  left out of the comparison only where PostgreSQL adds it itself and it changes nothing: where the constant is compared, or meets a `numeric` operand.
  An expression where PostgreSQL casts an integer column, or a column of a domain over `numeric`, to meet a `numeric` operand
  (`((a)::numeric / (2)::numeric)`) now converges as written, where it was reported changed after every `publish`.
- **A change of case in a literal or a quoted name is a change:** a publication's row filter (`WHERE (status = 'active')` becoming `'Active'`, or
  `flag` becoming `"Flag"`, another column), an aggregate's `INITCOND` (`'a'` becoming `'A'`) or a quoted function name in its options, a text search
  template, parser, or dictionary that only quoting sets apart, and a rule compared by its text (when the server cannot render it) were compared with
  letter case ignored, so `diff` reported no change and `publish` left the old definition in place. Case is now ignored only where PostgreSQL ignores it:
  in keywords and unquoted names.
- **A column rename is a rename wherever its table is in the file:** a `-- @renamed-from:` comment was read only when its `CREATE TABLE` was the first
  thing in the file. With anything before the table, even a comment line, it was ignored, or, depending on what came before, taken for another
  column of the table. `diff` showed the rename as a dropped and an added column, and `publish` refused
  it without `--allow-destructive` or, with it, lost the column's data. The warning for a mistyped annotation had the same fault.
- **Columns whose names differ only in letter case keep their own `DEFAULT` and generated expression:** in `CREATE TABLE t (ID int DEFAULT 1, "ID"
  int DEFAULT 2)`, `ID` is the column `id` and `"ID"` another, but `"ID"` was given `ID`'s `DEFAULT 1` (or its `GENERATED ALWAYS AS` expression), and
  `publish` deployed it so; `ALTER TABLE ... ADD COLUMN` had the same fault. Each column's clauses are now read from its own definition.
- **Objects written inside `CREATE SCHEMA` are created in that schema, each as written:** with `CREATE SCHEMA s CREATE TABLE a (...) CREATE TABLE b
  (...) CREATE INDEX ... CREATE VIEW ...`, the tables, views, indexes, sequences, triggers and grants were put in `public`; a second element took the
  first one's `DEFAULT`, generated expression, index key or trigger `WHEN`; an index's `WHERE` or a view's query ran on to the end of the statement,
  taking in the elements after it; and a trigger was deployed as the whole `CREATE SCHEMA`. Each element is now read as a statement of its own, in `s`
  (one that names another schema is an error, as in PostgreSQL), and a trigger is deployed with its table qualified.
- **A name written without a schema inside `CREATE SCHEMA s ...` is found in `s` first, as PostgreSQL finds it:** PostgreSQL creates each element
  with `s` first on the search path, so `nextval('q')`, `REFERENCES a`, a column of type `mood`, a view's `FROM a`, a function a `DEFAULT`, `CHECK`,
  index or trigger calls, and a grant's target are `s`'s when `s` has the name, and otherwise are looked up along the rest of the path. pgproj looked
  them up along the project's `searchPath` alone: a name only `s` had was a `build` error (or, in `nextval('q')`, a `references missing sequence`
  warning), and one in both `s` and `public` was taken to be `public`'s, so `publish` bound the element to the other object. `build`, the dependency
  order and `diff` now follow the object PostgreSQL picks, and `publish` deploys the elements as written with `s` put first on the search path
  around them (`SET search_path TO s, ...`, then the session's path back), so a database created by running the file and one created by `publish` are
  the same.
- **`diff` no longer stalls a busy database:** to compare what PostgreSQL rewrites, `diff` and `publish` create the project's objects on the target in a
  transaction that is rolled back, and rendering a rule or a policy locked its table until the whole comparison ended, waiting as long as it took to get
  the lock. Each rule, policy, and trigger is now rendered in a transaction of its own, and every rendering waits at most 2 seconds for a lock; an object
  that waits longer is compared without the rendering, with a warning that names it (`renderingLockWaits` in `diff --format json`); once one has waited
  on a table, nothing else on it is waited for in that run. `diff --lock-timeout` sets the wait, and `publish --lock-timeout` now bounds it too.
- **A table locked by another session no longer makes reading the database fail with "Exception while reading from stream":** while another session
  held a table `ACCESS EXCLUSIVE` (a `LOCK TABLE`, a long `ALTER TABLE`), `diff`, `publish`, `init`, `document`, and a run with `--source-connection`
  waited 30 seconds while they read the database, then failed with that message. Reading the database now waits for a lock as long as a rendering
  does (`--lock-timeout` for `diff` and `publish`, 2 seconds otherwise), then stops with an error that names the table and says to run it again:
  `Diff failed: the database could not be read, because another session holds a lock on public.orders (ACCESS EXCLUSIVE) that was not released within 2s.`
  Nothing is compared, written, or changed, and no session is left waiting behind the lock. The exit code is `1`, and `diff --format json` and
  `build --format json` write their document with the status `locked`.
- **`--lock-timeout` takes only what PostgreSQL takes:** a unit in capitals (`5S`) or a wait past the server's limit (about 24 days) is refused before
  anything is read, rather than failing once the database was read.
- **A trigger whose `WHEN` holds a row comparison converges:** `WHEN ((OLD.a, OLD.b) IS DISTINCT FROM (NEW.a, NEW.b))` (and `ROW(...)`, `IS NOT
  DISTINCT FROM`, `=`, `<>`, `<` between rows) was reported changed after every `publish`, and dropped and created again, since PostgreSQL stores it one
  column at a time. A trigger's condition is now compared as the server prints it, the project's rendered in a transaction that is rolled back, as
  policies and index predicates are.
- **An index key written with a `COLLATE` around it converges:** `CREATE INDEX ... ((name COLLATE "und-x-icu"), id)` or `((lower(name) COLLATE "C"))`
  was reported changed after every `publish` and dropped and created again, since PostgreSQL stores the `COLLATE` as the key's collation (and the first as
  a plain column key). Such a key is now compared the way PostgreSQL stores it; another collation is still a change, and the index is deployed as you
  wrote it.
- **An object whose expression names a project collation is created after it:** a collation named inside an expression, such as
  `CREATE INDEX ... ((n COLLATE app.ci))`, `(lower(n COLLATE app.ci))`, a partial index's `WHERE`, a `CHECK`, a column `DEFAULT` or a view's query, gave
  the object no dependency on the collation. A fresh `publish` could create the object first and fail with `collation "app.ci" ... does not exist`, and
  removing both dropped the collation first, which PostgreSQL refuses. Such an object, and a table whose partition key names a collation, is now
  created after the collation and dropped before it; an unqualified name is found along the `searchPath`. A changed collation that only such an object
  uses is now refused with a message, as one a column uses already was. The collations note lists the places not yet read.
- **An exclusion constraint keeps its elements' collation, operator class and ordering:** `EXCLUDE USING btree (n COLLATE "C" WITH =)`,
  `(n text_pattern_ops WITH =)` and `(n DESC NULLS LAST WITH =)` were deployed as `(n WITH =)`, a different constraint, and `diff` reported no
  difference either way. Each element is now deployed as written and compared as an index key is, so a constraint an earlier version deployed without
  them is found and recreated.
- **An index key or exclusion element that writes a default operator class or a schema-qualified built-in collation converges:** PostgreSQL stores
  `(n text_ops)` as `(n)` and `COLLATE pg_catalog."C"` as `COLLATE "C"`, so `diff` reported such an index as changed after every `publish`, which
  dropped and created it again. A class the project writes is now compared with the class the database's key actually uses, and the collations are
  compared as a column's are; both are still deployed as written.
- **Two collations named alike are no longer taken for one:** a column, domain, index key, exclusion element, partition key or composite field
  using `app."CI"` where the project says `app.ci`, or `other.ci` where the project's `ci` is found along the `searchPath` in another schema, was
  reported as unchanged. A collation name is now compared as PostgreSQL resolves it: a quoted name keeps its case, and an unqualified name is the
  collation the `searchPath` finds. `"C"` and `pg_catalog."C"` are still one collation, as is a `public` collation named with or without its schema.
- **A column's collation is changed by `publish`:** a column whose only difference was its collation was reported by `diff`, but the script had no
  statement for it (`-- No column-level changes detected`), so the column kept its old collation. `publish` now writes
  `ALTER TABLE ... ALTER COLUMN ... TYPE <type> COLLATE <collation>`, dropping and creating a view on the column around it as it does for a type change,
  and names it among the changes that lock the table: PostgreSQL builds the column's indexes again, and keeps the rows. A type change on a column with a
  collation also keeps that collation now; it took the new type's default before. A partitioned table's column, given another type or collation, is
  changed by the parent's `ALTER` alone, which PostgreSQL carries to the partitions: an `ALTER` on each partition was written too, which PostgreSQL
  refuses, and the publish failed. A column in a partition key, which cannot be altered, now stops `publish --execute` before anything runs, naming the
  table.
- **A quoted mixed-case operator class is deployed quoted:** an index key or exclusion element naming `"My_Ops"` was written as `My_Ops`, which
  PostgreSQL folds to `my_ops`, and the publish failed. A plain class name is still written bare.
- **Shortened text is no longer cut through the middle of an emoji:** text pgproj shortens to a fixed length (the statement quoted in a failed-publish
  message, a long value in the `diff` change list, the snippet of a statement that is not modeled, the description of a `--concurrently` step) was cut
  by UTF-16 code units, so a character outside the Basic Multilingual Plane at the cut was split in half. The cut now falls between characters. Where
  it mattered most, `publish --comments-only` quotes the head of a skipped comment in the SQL it runs: with an emoji at the cut (a very long object
  name) the publish failed with "Unable to translate Unicode character"; it now skips the comment with its warning. The temporary names of a rebuilt
  index and of an enum type swapped in place, shortened to PostgreSQL's 63 bytes, no longer end in half an emoji either.
- **A trigger state set on a view's trigger is refused by `build`:** `ALTER TABLE <view> DISABLE TRIGGER t` (and `ENABLE`, `ENABLE REPLICA`, `ENABLE ALWAYS`,
  `TRIGGER USER`, `TRIGGER ALL`), written for a view's `INSTEAD OF` trigger, passed `build`, and then `publish --execute` failed with PostgreSQL's error 42809 and
  rolled back, since only a table's or a foreign table's triggers have a firing mode. `build` now reports an error on the statement, naming the view and saying
  that its triggers cannot be enabled or disabled, and `publish` stops before it touches the database. `TRIGGER USER` and `TRIGGER ALL` on a view no longer
  say that the project does not declare the table. A view's rule state (`ALTER TABLE <view> DISABLE RULE r`, and the `ENABLE` forms), which PostgreSQL refuses the same way, is refused too; a table's
  trigger and rule state are accepted as before.
- **`document` keeps tables and schemas whose names differ only in case apart:** with `app.t` and `app."T"`, each table's page listed the constraints,
  indexes, triggers, and policies of both, and the totals counted them twice; the entity relationship diagram could draw one table's foreign key from
  the other. Each table now lists only its own, and the diagram draws each foreign key from the table that has it. Schemas `app` and `"App"` were
  documented as one schema holding both schemas' tables; they are now two, listed in a fixed order.
- **`build` refuses a publication row filter PostgreSQL would refuse:** `CREATE PUBLICATION p FOR TABLE app.t WHERE (st = 'on')`, with `st` an enum,
  passed `build` and failed at `publish` with `0A000 invalid publication WHERE expression`. A row filter takes only built-in types, constants,
  built-in operators and collations, and immutable built-in functions (PostgreSQL 15 to 18 agree), so `build` now reports, naming the publication, the
  table, and the element: a column of a user-defined type (an enum, a domain, a composite, an extension's type, an array of one), a cast to one, a
  user-defined function (an immutable one too), operator, or collation, a system column (`ctid`, `xmin`), a function that is not immutable (`now()`,
  `random()`, `current_date`), a subquery, an aggregate, and a window function. `publish` refuses the project before it touches the database. A function
  or type that is neither built in nor declared is reported like a missing function (a warning unless the project lists `schemas` and declares no extension). A stable
  built-in outside the known ones (`to_char(timestamptz, text)`) and a cast through text (`n::text`) are still left to the server; the publications
  note lists the limits.
- **`build` warns when a row filter uses a column outside the replica identity:** when a publication publishes `UPDATE` or `DELETE`, PostgreSQL
  requires every column of a table's row filter to be in the table's replica identity (the primary key, the index of `REPLICA IDENTITY USING INDEX`, or
  every column with `FULL`). It checks only when the table is updated or deleted from, so `publish` succeeded and the application's later statement
  failed with `cannot update table`. `build` now warns, naming the publication, the table, and the column, for a table whose identity is the primary key, an
  index, `NOTHING`, or missing (no primary key). It is a warning because the deploy itself succeeds; stating `REPLICA IDENTITY FULL`, filtering on the
  identity columns, or a `publish` option without `update` or `delete` clears it. Partitioned tables and partitions are not checked.
- **`build` warns when a publication publishes `UPDATE` or `DELETE` on a table with no replica identity key:** a table with no primary key (and the default
  identity), or with `REPLICA IDENTITY NOTHING`, makes every `UPDATE` and `DELETE` on it fail with `cannot update table ... because it does not have a
  replica identity and publishes updates`, with or without a row filter. PostgreSQL accepts the publication, so `publish` succeeded and the application broke
  later. `build` now warns, naming the publication and the table, for each table a `FOR TABLE`, `FOR TABLES IN SCHEMA` or `FOR ALL TABLES` publication covers
  (unlogged and foreign tables, which are not published, are left out). Insert-only and truncate-only publications, and tables with a primary key, `FULL`, or
  `USING INDEX`, stay quiet. A keyless table with a row filter gets this one warning instead of the filter's. Partitioned tables and partitions are not checked.
- **An operator symbol the project also defines for another type no longer causes a false dependency cycle:** pgproj matched an operator used in an
  expression or a SQL body to the project's operators by its symbol alone, so a project that defined `<` for a domain over `int8`, run by a SQL function
  comparing two `int8` values with `<`, failed `publish` and `diff` with `A cycle was detected in the dependency graph`, though PostgreSQL runs the script as
  written. An operator is now matched by its operand types where they are known (a cast, a typed or numeric literal, a column, a routine's parameter), as
  PostgreSQL resolves it: an operator that takes exactly those types wins, a built-in one too. Where they are not known, every operator of the name is still
  used for ordering, as before. And an operator's own functions (`FUNCTION`/`PROCEDURE`, `RESTRICT`, `JOIN`) are never ordered after it, whatever their
  bodies use. The workarounds (`int8lt($1, $2)`, or `OPERATOR(pg_catalog.<)`) are no longer needed.

### Documentation

- **The README and the destructive-changes note say plainly that pgproj comes with no warranty:** a publish can drop objects and their data,
  pgproj is provided "as is" under the Apache License 2.0 (sections 7 and 8), and they advise a `--dry-run` first, a copy to try changes on, and backups.

### Contributing

- **The CLA check on pull requests runs on pgproj's own workflow,** in place of a third-party action that was archived and no longer gets fixes. Signing
  is unchanged: reply to the bot's comment with the sentence in [`CLA.md`](CLA.md). A comment saying `recheck` runs the check again.

## [0.3.0] - 2026-11-10

### Installing

- **Linux builds work with OpenSSL 4**, so pgproj connects to databases on Fedora 45 and later, where 0.2.1 stopped with
  `No usable version of libssl was found`. They are built on a .NET runtime that loads OpenSSL 4, and the `.deb` also accepts `libssl4`.

### Commands

- **With `--source-connection`, the direction is the first line:** `diff` and `publish` printed the source's diagnostics (`No diagnostics.`) before the
  `Source A -> Target B` line; it now comes first, as the documents say.
- **`publish --apply-secrets` refuses a name no user mapping uses:** a misspelt name sent nothing and the run reported success, leaving the old secret in
  place. It now stops before anything runs (a plan warns), naming the variables the project's user mappings do use.
- **`publish --execute` says what uses an object it refuses to change:** when a change cannot be made while something uses the object (a base type a
  column uses, a foreign table a view reads moved to another server, a collation in use), the refusal now gives the reason and names what uses it, which
  only a `--dry-run`'s `-- TODO` comment did before.
- **An index whose expression compares a column with an untyped literal converges:** `CREATE INDEX ... ((status = 'open'))` on an enum column was
  reported changed after every `publish` and dropped and created again, since PostgreSQL stores the literal with its cast (`'open'::status`). An
  index's expression keys are now compared as PostgreSQL renders them, as a partial index's predicate already was; what is deployed is still what you wrote.
- **A project of more than about a thousand files no longer crashes `diff` and `publish` on Linux:** after reading the project, the command ended
  with a segmentation fault (exit code 139) and no message at its first connection to the database (seen with GitLab's schema, 2,753 files). The parser
  took one of the process's 1,024 thread-local keys for each file and never gave it back, leaving none for the TLS library; it now parses on threads it
  uses again. 0.2.1 has it too. Windows was not affected.
- **The script `publish` prints or writes is atomic:** it starts with `BEGIN;` and ends with `COMMIT;`, so `psql -f deploy.sql` applies all of it or,
  when a statement fails, none of it, as `--execute` does. The warning that it was not wrapped in a transaction is gone, and so is the advice to use
  `psql --single-transaction`, which now only adds warnings. A `SET lock_timeout` comes before the `BEGIN`. With `--concurrently`, its statements come
  after the `COMMIT`; with tenants, each part is a transaction of its own; for both, `publish` advises `psql -v ON_ERROR_STOP=1 -f`. `--execute` is
  unchanged.
- **Variables in the deploy scripts:** the project's pre- and post-deploy scripts, and a tenant's, can name a value with psql's syntax, `:'name'` or
  `:"name"`, instead of writing it, for a password or a value that differs between environments. `publish --execute` takes it from the environment
  variable `PGPROJ_VAR_<name>`, only in what it runs, and refuses to run when one is not set; the value is never printed and is masked in an error. A
  printed or written script keeps the variables, and `publish` names them, so it runs with `psql -v name=value -f`. `build` checks the scripts without
  the values. `pgproj about` lists the variables set, never their values. Before, a variable in the project's own scripts was an error, and a tenant's
  scripts could use only `tenant_schema` and `tenant_id` ([Variables in the deploy scripts](docs/notes/variables.md)).
- **An enum type that loses or reorders a label is rebuilt under the columns that use it**, instead of being refused: the old type is renamed out of
  the way, the new one created, each column moved to it (arrays too), and the old one dropped, with the columns' defaults, and the views, checks, and
  partial and expression indexes on them, and the owner the project states for the type, put back. A removed label needs `--allow-destructive`, and
  a row that still holds it stops the publish in words; a reorder does not need consent. A label marked `-- @renamed-label: old -> new` above the `CREATE TYPE` is renamed in place
  ([Enum types](docs/notes/enum-types.md)).
- **A composite type that retypes a field while table columns use it is rebuilt under them**, where `publish` used to write an `ALTER ATTRIBUTE ... TYPE`
  that PostgreSQL refused: the old type is renamed out of the way, the new one created, and each column moved to it (arrays too) with its value built
  field by field, by name, and read through text, so a value that no longer fits stops the publish in words instead of being cut; the columns' defaults,
  and the views, checks, and partial and expression indexes on them, are put back. A narrowed field needs `--allow-destructive`; a widened one does not.
  Adding and dropping fields are still done in place ([Composite types](docs/notes/composite-types.md)).
- **`build` reports transaction control in the deploy scripts:** a `COMMIT`, `ROLLBACK`, or other statement that ends the transaction, and a statement
  PostgreSQL refuses inside one (`VACUUM`, `CREATE INDEX CONCURRENTLY`, `CREATE DATABASE`, ...), are errors at their line, so `publish` does not run;
  a `BEGIN` is a warning. Before, a `COMMIT` in a pre-deploy script committed what ran before it, and `publish --execute` then failed with
  `Transaction is already completed`, leaving that part applied.
- **Privileges on types and domains are modeled:** `GRANT USAGE ON TYPE` or `ON DOMAIN` (enum, composite, and range types, and domains) is deployed,
  read back from the database, compared by `diff`, and written by `init` in the type's file, where before it was a warning and ignored. PostgreSQL gives
  `USAGE` on every new type to `PUBLIC`; a project takes that away with `REVOKE USAGE ON TYPE ... FROM PUBLIC` (the form `pg_dump` writes), the one
  `REVOKE` pgproj reads, and a type without it is compared as having the default. Taking it away from a type that exists needs `--allow-destructive`. A
  type `publish` drops and creates, or rebuilds under its columns, now gets its privileges back; before, it came back with the default, silently.
  **If a database revoked `PUBLIC`'s `USAGE` on a type and the project does not say so, `diff` now reports it, and `publish` gives it back**: add the
  `REVOKE` to the project (`init` writes it), or set `excludeGrants`. `publish` warns before anything runs when it gives `PUBLIC` a privilege on
  something the database already has ([Privileges on types and domains](docs/notes/type-privileges.md)).
- **A function or procedure `publish` drops and creates keeps `PUBLIC`'s `EXECUTE` revoked:** before, a routine recreated to change its return type or
  arguments came back executable by every role after its `EXECUTE` had been revoked from `PUBLIC` (a `SECURITY DEFINER` routine included), and `diff`
  reported no change. `REVOKE EXECUTE` or `ALL ON FUNCTION|PROCEDURE ... FROM PUBLIC` (the form `pg_dump` writes) is now read, deployed, compared, put back
  on a recreated routine, and written by `init` in the routine's file; taking it away from a routine that exists needs `--allow-destructive`.
  `ALTER DEFAULT PRIVILEGES [FOR ROLE r] REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC` (or `USAGE ON TYPES`), without `IN SCHEMA`, is read and deployed too, and
  a routine or type the project does not revoke on its own is then allowed with or without the default. **If a database revoked `PUBLIC`'s `EXECUTE` on a
  routine and the project does not say so, `diff` now reports it, and `publish` gives it back**: add the `REVOKE` to the project (the warning lists it,
  and `init` writes it), or set `excludeGrants`. The warning before anything runs now spells out each privilege given to `PUBLIC`, what every role can then
  do, which routines are `SECURITY DEFINER`, and the statement that keeps it revoked ([Privileges on functions and
  procedures](docs/notes/routine-privileges.md)).
- **An object created under default privileges converges:** PostgreSQL gives a new object what `ALTER DEFAULT PRIVILEGES` names, and pgproj used to
  report that as a grant to revoke, so the publish after the one that created a table in a database with such a rule planned a `REVOKE`. What one of the
  project's rules may give an object is now allowed and not required (a rule is not retroactive, so an older object without it is not changed either), and
  `publish` writes the rules before the objects they cover, so an object created in the same publish gets what they give
  ([Default privileges](docs/notes/default-privileges.md)).
- **A default-privileges rule on types or functions without `IN SCHEMA` converges:** PostgreSQL then stores the kind's whole default list, `PUBLIC`'s
  built-in `USAGE` on types or `EXECUTE` on functions included, and pgproj read that entry as a rule the project did not state, so `diff` reported it after
  every publish and `publish` planned `ALTER DEFAULT PRIVILEGES REVOKE ALL PRIVILEGES ON TYPES FROM PUBLIC`, a destructive change. It is now PostgreSQL's
  default and is not compared, and `init` no longer writes it ([Default privileges](docs/notes/default-privileges.md)).
- **`PUBLIC`'s privileges on the `public` schema are compared:** before, a database that had revoked `PUBLIC`'s `USAGE` on `public` showed no
  difference, and a project's `REVOKE ... ON SCHEMA public FROM PUBLIC` was a warning and ignored. `REVOKE USAGE`, `CREATE`, or `ALL ON SCHEMA public FROM
  PUBLIC` (the form `pg_dump` writes) is now read, deployed, compared, and written by `init` in `Schema/public/public.sql`; taking a privilege away needs
  `--allow-destructive`, on a new database too, since `public` always exists. A project that says nothing wants `USAGE` for `PUBLIC`, PostgreSQL's
  default. `CREATE`, which `PUBLIC` has there only on PostgreSQL 14, is compared only when the project revokes it, and never given back. **If a database
  revoked `PUBLIC`'s `USAGE` on `public` and the project does not say so, `diff` now reports it, and `publish` gives it back** after the warning: add the
  `REVOKE` to the project (`init` writes it), or set `excludeGrants` ([Privileges on the public schema](docs/notes/public-schema-privileges.md)).
- **Base types are modeled:** `CREATE TYPE name (INPUT = ..., OUTPUT = ...)`, written as `pg_dump` writes it (a shell, the input and output functions, the
  definition), is deployed, read back from the database, compared, and written by `init` in the type's file with its shell and functions. Before, `build`
  warned about it and left it and its functions out, and the type had to be created by hand. `publish` creates the shell, the functions, then the type as
  written, and runs them only with `--allow-superuser-statements`, since PostgreSQL lets only a superuser create a base type. `RECEIVE`, `SEND`,
  `TYPMOD_IN`, `TYPMOD_OUT`, `ANALYZE`, `SUBSCRIPT`, and `STORAGE` are changed in place with `ALTER TYPE ... SET`; any other change drops the type and its
  functions and creates them again, or is refused, naming what uses the type, when something does. A removed type is dropped with `CASCADE`, after a
  check that only its own functions depend on it. Every option is compared with PostgreSQL's default for one not stated, and `LIKE` with the values the
  database has ([Base types](docs/notes/base-types.md)).
- **Foreign data wrappers, servers, and user mappings are modeled:** `CREATE FOREIGN DATA WRAPPER`, `CREATE SERVER`, and `CREATE USER MAPPING`, with
  their grants, owners, and comments, are deployed, read back, compared, and written by `init`, where before `build` warned about them and left them out.
  A server's or mapping's option can name its value with a variable, `:'name'`, given in `PGPROJ_VAR_<name>`: such a value, and any `password`, is never
  compared, read back, or shown. A mapping's secret is sent when the mapping is created; the new `publish --apply-secrets [names]` sends the current values
  to mappings that exist. `init` writes each password as a variable and names the variables to set. A wrapper of the project's own needs
  `--allow-superuser-statements`; dropping a server or a mapping needs `--allow-destructive` ([Foreign data](docs/notes/foreign-data.md)).
- **Foreign tables are modeled:** `CREATE FOREIGN TABLE`, with its server and options, its columns' options, and its `CHECK` constraints, triggers,
  statistics, grants, owner, and comments, is deployed, read back, compared, and written by `init` to `Schema/<schema>/ForeignTable/`, where before
  `build` warned about it and left it out. A foreign table can be a partition. The forms `pg_dump` writes after it (`ALTER FOREIGN TABLE ... ALTER COLUMN
  ... OPTIONS`, `... OWNER TO`, `COMMENT ON FOREIGN TABLE`) are read too. Options change in place; a move to another server drops and creates the table,
  and is refused while a view or anything else uses it; dropping one needs `--allow-destructive`, dropping its column does not (its rows are the
  server's). `build` reports an index, or a constraint other than `CHECK` and `NOT NULL`, on a foreign table as an error, since PostgreSQL refuses
  them. `IMPORT FOREIGN SCHEMA` is still a warning and ignored ([Foreign tables](docs/notes/foreign-data.md#foreign-tables)).

### Library

- **`PublishResult.Script` and `PublishPart.Script` carry `BEGIN;` and `COMMIT;`**; `PublishPart.TransactionalScript` stays without them, for a program
  that runs it in a transaction of its own. `PublishNoticeKind.NotTransactional` is now raised only for a `--concurrently` script or one with tenants.
- **`PublishRequest.Variables`** gives the deploy scripts' variables their values for `PublishMode.Execute`, and **`PublishNoticeKind.Variables`** is the
  warning of a plan whose kept script uses variables, and the refusal of a run that lacks one.
- **`PublishNoticeKind.PublicGrant`** is the warning that the script gives `PUBLIC` a privilege on an object the database already has.
- **`PublishRequest.ApplySecrets`** sends the secrets of user mappings that exist again (`publish --apply-secrets`): null for none, empty for every variable
  their options name, or the variables to send.

## [0.2.1] - 2026-10-23

### Installing

- **The Windows builds are signed**: `pgproj.exe`, pgproj's DLLs, and the `.msi`, with a timestamped signature whose publisher is Cory Maass, so Windows
  shows who made them and that they have not been changed.

## [0.2.0] - 2026-10-23

### Commands

- **`pgproj about`** prints what a bug report needs, safe to paste into an issue: pgproj's version and how it was installed, the operating system and
  .NET runtime, whether PostgreSQL's parser loads, the project it finds, and the target and source databases with where each connection came from, the
  server's PostgreSQL version, and whether the role is a superuser and can create temporary objects. A project it cannot find and a database it cannot
  reach are reported, not errors; no password is printed.

### Library

- **`PgProjEngine.AboutAsync`** (`AboutRequest`, `AboutResult`, `AboutProject`, `AboutConnection`): the same description for a program, for a support or
  diagnostics page.

## [0.1.0] - 2026-10-23

The first release of pgproj: a PostgreSQL database's schema kept as plain SQL files in source control, built, compared with a
live database, and deployed, the way SQL Server Data Tools does it for SQL Server.

### Commands

- **`pgproj build`** parses every SQL file of a project with PostgreSQL's own parser (libpg_query), checks the references
  between objects, and reports each problem as `file:line:column-endLine:endColumn`, the range an editor can underline: a missing table, type, or function, a duplicate, or a cycle too, at the name or statement it is about. A statement pgproj does not model is a warning naming it,
  never silently dropped. `--dump-model` writes the model it built. `--format json` writes the result as one JSON document for an editor or CI: the project, the
  documents read, the diagnostics with their ranges, and the counts; with `--source-connection`, the database built, and a document too when it is refused or
  cannot be reached.
- **`pgproj diff`** compares the project with a live database and lists what is added, removed, and changed, property by
  property. `--format json` writes the comparison as one JSON document for CI (the engine's result: `schemaVersion`, `status`, the project and the documents read, the diagnostics with their ranges, the changes, and the counts; when nothing could be compared, its status and what was read), and `--exit-code` exits with `2` when there are differences, for a
  drift check.
- **`pgproj publish`** writes the script that brings a database up to date, in dependency order, and with `--execute` runs it in
  one transaction. Objects in the way of a change (a view on a retyped column, say) are dropped and created again around it.
  `--dry-run` and `--output` show the script first.
- **`pgproj init`** scaffolds a new project from an existing database, one file per object, and says what it cannot read.
  `--schemas`, `--exclude-schemas`, and `--report` choose what is scaffolded and describe the run.
- **`pgproj document`** writes a data dictionary and an entity relationship diagram as HTML, Markdown, and JSON, from the
  project or from a database. The documentation lives in `COMMENT ON` text, with optional `@tag: value` lines
  ([`documentation.md`](documentation.md)).
- **`--erd`** on `init`, `build`, `diff`, and `publish` draws the project's tables as a Mermaid diagram.
- **`--verbose`** and **`--quiet`** on every command; passwords are masked in everything pgproj prints.

### Library

- **`PgProj.Engine`**, the pipeline as a .NET library, which every command runs through: `PgProjEngine.BuildAsync`, `CompareAsync`, `PublishAsync`,
  `ScaffoldAsync`, and `DocumentAsync` do what `build`, `diff`, `publish`, `init`, and `document` do and return results instead of printing them: a status for
  every problem a user can cause, diagnostics with their file and range, the change set, typed warnings and refusals with the objects they name, the script,
  and the files' text. The engine never prints, writes a file, or exits.
- **The project's files from anywhere:** from disk, from memory (a web service that receives a project), or from an editor's unsaved buffers laid over the
  disk, with each buffer's version reported back; `pgproj.json`'s settings can be passed as an object. Or from a live database: `BuildRequest.SourceConnectionString`
  builds a database in place of the project's files, as `build --source-connection` does (`BuildStatus.Refused` and `ConnectionFailed`, `BuildResult.Source`).
- **Passwords masked by the engine:** every message a result holds or an event carries (statuses, diagnostics, warnings and refusals, a failed statement's report,
  what `init` and `document` say) is masked before a program sees it, so a front end needs no masker of its own. The deployment SQL is never masked: a secret a
  project puts into its SQL on purpose is deployed, printed, and written as it is.
- **`PublishAsync`** plans the script, or plans and runs it (it plans again on its own connection, so what runs is what the database needs then), with the same
  consents `publish` asks for. `ScaffoldAsync` and `DocumentAsync` return the files and write none.
- **Building again after an edit:** a `ParseCache` kept by an editor and passed on each build (`BuildRequest.ParseCache`) parses only the files whose text
  changed since the last build.
- **Checking one document as it is typed:** `PgProjEngine.CheckDocumentAsync` gives one file's syntax diagnostics (and a deploy script's check) without a
  whole build, in milliseconds on a project of any size; the semantic checks still come from `BuildAsync`.
- **Progress and cancellation:** events as the run goes, in the words the command line's `--verbose` prints, and a cancellation token on every call.
- **One JSON document:** `BuildResult.ToJson` and `CompareResult.ToJson`, what `build --format json` and `diff --format json` print, with `schemaVersion` 1.
- **Pre-release:** the API may change before 1.0, and each change is listed here; from 1.0 it follows semantic versioning.
- **A NuGet package:** `PgProj.Engine` on nuget.org, with the same version as the command line (`dotnet add package PgProj.Engine`). It carries PostgreSQL's
  parser for win-x64, win-arm64, linux-x64, linux-arm64, and osx-arm64, and a build for another runtime fails with error `PGPROJ001`; symbols and Source Link
  are included. [Using pgproj as a library](docs/library.md) says how to use it, and [Adding a shell](docs/shells.md) how to put a new front end over it.

### Connections and environments

- A connection has a direction: the **source** is a database a command reads (`--source-connection`,
  `PGPROJ_SOURCE_CONNECTION`), the **target** the database `diff` and `publish` compare with and change
  (`--target-connection`, `PGPROJ_TARGET_CONNECTION`, or `targetConnectionString` in `pgproj.json`). `init` records where a
  project came from and never names a target.
- `diff` and `publish` with `--source-connection` use a live database as the desired state, to promote a change from one
  environment to another or check two for parity ([Promoting between environments](docs/notes/promoting-environments.md)).

### What is modeled

- Schemas, tables (columns, defaults, identity and generated columns, constraints, storage parameters, inheritance,
  partitioning, `LIKE`), indexes, views and materialized views, functions and procedures in any language, types (enum,
  composite, range, domain), sequences, triggers, row-level security policies, rules, extensions, event triggers, casts,
  operators, aggregates, collations, text search dictionaries and configurations, extended statistics, publications, grants,
  role memberships, default privileges, owners, and comments. The full list, and what is not modeled, is in
  [What is supported](docs/notes/supported-objects.md).
- A project converges: after a `publish`, `diff` finds nothing. Views, defaults, checks, policies, and other expressions are
  compared as PostgreSQL itself renders them, so a cosmetic difference is not a change.
- Columns are renamed in place with a `-- @renamed-from: old_name` comment ([Renaming columns](docs/renaming-columns.md)).
- A schema per tenant: a `tenants` block in `pgproj.json` keeps one template for every tenant's schema, which `diff` compares
  and `publish` deploys tenant by tenant ([Schema-per-tenant databases](docs/notes/tenants.md)).
- `predeploy` and `postdeploy` scripts, with `:r` includes and `-- pgproj: run when=changed` markers.

### Safety

- `publish --execute` refuses, before anything runs, a change that can lose data or access (a dropped table or column, a
  narrowing type change, a revoked grant, a changed owner) unless `--allow-destructive` is given
  ([Destructive changes](docs/notes/destructive-changes.md)).
- It also refuses a construct the server is too old for, a tablespace or role the server lacks, a statement only a superuser
  can run (unless `--allow-superuser-statements`), and a script that needs more locks than the server's lock table holds
  (unless `--allow-lock-limit`).
- Changes that rewrite or lock an existing table are named before anything runs; `--lock-timeout` bounds each lock wait, and
  `--concurrently` builds new indexes and validates new constraints without blocking writes
  ([Locks and large tables](docs/notes/locks.md)).
- A failed statement is named with the server's message, hint, and detail, and the transaction is rolled back.
- `publish --comments-only` deploys only the `COMMENT ON` statements, to publish documentation without touching the schema.

### Platforms and packaging

- PostgreSQL 14, 15, 16, 17, and 18 ([PostgreSQL versions](docs/notes/postgresql-versions.md)).
- Self-contained builds (no .NET installation needed) for Linux (x64, arm64), Windows (x64, arm64), and macOS (Apple silicon):
  `.tar.gz`, `.zip`, `.deb`, `.rpm`, and an `.msi` installer, with `SHA256SUMS.txt` (signed), a software bill of materials, and build provenance
  (`gh attestation verify <file> --repo CoryGM/pgproj`).
- **A .NET tool** on nuget.org: `dotnet tool install --global pgproj`, with the same version as the other builds, for any of those platforms with the
  .NET 10 runtime installed.
- **Signed apt and dnf repositories** for Debian, Ubuntu, Fedora, and RHEL, on amd64 and arm64, at [corygm.github.io/pgproj](https://corygm.github.io/pgproj/):
  `apt install pgproj` and `dnf install pgproj`, with updates through the system's own. A `stable` channel for releases and a `testing` channel for
  release candidates. The `.rpm` packages are signed with the same key. The `.deb` and `.rpm` install
  what pgproj needs from the system, the Kerberos library included; on a Linux system without it, connections do not try GSSAPI, so nothing is printed
  about it.
- Licensed under the Apache License 2.0. pgproj is not accepting contributions yet; when it does, they will require a signed Contributor License Agreement
  ([`CLA.md`](CLA.md)).
