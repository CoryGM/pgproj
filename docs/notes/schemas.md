# Schemas and unqualified names

The live database is read with `search_path` set to `public`, whatever the connecting role's own path is.

**A declared schema is created.** A schema the project declares with `CREATE SCHEMA` is created by `publish` (`CREATE SCHEMA IF NOT EXISTS`) when the database lacks it, even with nothing in it, and `diff` shows it as `+ Schema name`: a schema declared for another tool to fill, such as Supabase's `storage` or `vault`, is there after a publish. `publish` also creates a schema an added object, owner, or grant needs. The comment on a declared schema is compared only when the project states one (`COMMENT ON SCHEMA`; `IS NULL` states none), so a comment set in the database is otherwise kept. `public` and the system schemas are never created.

**Objects written inside `CREATE SCHEMA`.** `CREATE SCHEMA s CREATE TABLE ... CREATE VIEW ... CREATE INDEX ... CREATE SEQUENCE ... CREATE TRIGGER ...
GRANT ...` declares the schema and each of those objects, as PostgreSQL does: each element is in `s` whether or not it names the schema (an element that
names another schema is an error, as PostgreSQL makes it), and the table of an index or a trigger is the one in `s`. Each element is read as a statement
of its own, so its `DEFAULT`, generated expression, index key and `WHERE`, view query and trigger `WHEN` are its own. A trigger is deployed as written,
with `s.` put before its table, so `publish` finds the table whatever the search path. Another unqualified name an element writes (a foreign key's table, a
grant's target) is taken to be in `s`, where PostgreSQL looks first; when the project's `searchPath` names a schema other than `public`, it is still
looked up along that path, so a name that is in both `s` and a schema on the path is found on the path (PostgreSQL would find the one in `s`). A name inside an expression or a query (a view's `FROM`, a function a `DEFAULT` calls,
a trigger's function) is deployed as written and run on the project's `searchPath`, not with `s` first as PostgreSQL does while it creates the
elements: one that only `s` has is a `build` error saying so, and writing it as `s.name` deploys it. A sequence named inside a string, as in
`nextval('q')`, is looked up along the project's `searchPath` like any other unqualified name, and `s` is not looked in first: a `q` that only `s` has (declared inside the
`CREATE SCHEMA` or beside it) is reported as `references missing sequence 'q'` (a warning, or an error with the project's `schemas`), while a `q` in `public` is found. Write `nextval('s.q')`. `CREATE SCHEMA AUTHORIZATION CURRENT_USER` with elements has no name to put them in, so they go
in the default schema, with a warning. `init` writes each object as a statement of its own.

**Schemas are never dropped.** `publish` creates a schema as above, but a schema the database has that the project no longer has anything in is left in place: its objects are reported as removed and dropped as usual (with `--allow-destructive`), the schema itself is not. `diff` and `publish` warn and name each such schema; drop it yourself (`DROP SCHEMA ...`) if it is no longer wanted. `public` and the system schemas are never named. This is the user's decision (2026-10-02); the behaviour is unchanged, only the warning is new.

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
