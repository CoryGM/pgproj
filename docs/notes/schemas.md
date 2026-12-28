# Schemas and unqualified names

The live database is read with `search_path` set to `public`, whatever the connecting role's own path is.

**A declared schema is created.** A schema the project declares with `CREATE SCHEMA` is created by `publish` (`CREATE SCHEMA IF NOT EXISTS`) when the database lacks it, even with nothing in it, and `diff` shows it as `+ Schema name`: a schema declared for another tool to fill, such as Supabase's `storage` or `vault`, is there after a publish. `publish` also creates a schema an added object, owner, or grant needs. The comment on a declared schema is compared only when the project states one (`COMMENT ON SCHEMA`; `IS NULL` states none), so a comment set in the database is otherwise kept. `public` and the system schemas are never created.

**Objects written inside `CREATE SCHEMA`.** `CREATE SCHEMA s CREATE TABLE ... CREATE VIEW ... CREATE INDEX ... CREATE SEQUENCE ... CREATE TRIGGER ...
GRANT ...` declares the schema and each of those objects, as PostgreSQL does: each element is in `s` whether or not it names the schema (an element that
names another schema is an error, as PostgreSQL makes it), and the table of an index or a trigger is the one in `s`. Each element is read as a statement
of its own, so its `DEFAULT`, generated expression, index key and `WHERE`, view query and trigger `WHEN` are its own. A trigger is deployed as written,
with `s.` put before its table, so `publish` finds the table whatever the search path. PostgreSQL creates each element with `s` first on the search
path, ahead of the rest of the session's path, and so does hkmast: a name an element writes without a schema (a foreign key's table, a column's type,
a view's `FROM`, a function a `DEFAULT`, `CHECK`, index or trigger calls, a trigger's function, a grant's target, a column's or an index key's `COLLATE`, a
sequence named in a string as in `nextval('q')`) is `s`'s when `s` has it, declared inside the `CREATE SCHEMA` or beside it, and otherwise is looked up along the project's
`searchPath`. A name in both `s` and `public` is `s`'s; a name written with its schema is the one written. `build`, the dependency order and `diff`
follow that object, and `publish` deploys the elements as written, with `SET search_path TO s, <the project's searchPath>` before them and the
session's path put back after (`RESET search_path` when the project sets no `searchPath`); with `publish --concurrently`, the statements that build such an
index after the commit are wrapped the same way, each run of them. The same object written as a statement of its own, such
as `CREATE VIEW s.v AS ...` after the `CREATE SCHEMA`, is created on the session's path, as PostgreSQL creates it, so its unqualified names are
looked up along the project's `searchPath` alone. `CREATE SCHEMA AUTHORIZATION CURRENT_USER` with elements has no name to put them in, so they go
in the default schema, with a warning. `init` writes each object as a statement of its own.

**Tables, views and sequences share one set of names.** A name a query reads without a schema (`FROM s`) is looked up along the `searchPath`, and the first schema
that has a table, a view, a materialized view or a sequence of that name decides, as in PostgreSQL: with `public.s` a sequence and `app.s` a table, `FROM s` on the path
`public, app` reads the sequence. A sequence that is only in a schema off the path is an error, as a table is.

**Schemas are never dropped.** `publish` creates a schema as above, but a schema the database has that the project no longer has anything in is left in place: its objects are reported as removed and dropped as usual (with `--allow-destructive`), the schema itself is not. `diff` and `publish` warn and name each such schema; drop it yourself (`DROP SCHEMA ...`) if it is no longer wanted. `public` and the system schemas are never named. This is the user's decision (2026-10-02); the behaviour is unchanged, only the warning is new.

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
