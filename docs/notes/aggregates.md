# Aggregates

Aggregates are modeled: ordinary, `(*)`, ordered-set `(direct ORDER BY ordered)`, with no direct arguments too (`(ORDER BY ordered)`), and hypothetical-set, in the current and the old `BASETYPE` syntax.

```sql
CREATE AGGREGATE name (arguments) (SFUNC = ..., STYPE = ..., ...);
```

An aggregate is identified like an overloaded function, by its schema, its name, and its argument types. `init` writes each one to
`Schema/<schema>/Aggregate/<name>.sql`.

## Order and comparing

An aggregate is deployed after the state, final, combine, and moving-aggregate functions and the types it uses, and before whatever calls it (a view, a
default, a `CHECK`, a routine body), whatever order the files are in. It is read back from `pg_aggregate` and compared option by option; an option the
project leaves out and PostgreSQL defaults (`PARALLEL = UNSAFE`, `FINALFUNC_MODIFY`, a zero `SSPACE`) is not a difference. Keywords (`PARALLEL = SAFE`)
are compared ignoring case; an initial value (`INITCOND = 'a'` against `'A'`) and a quoted function name are compared exactly.

An argument's name (`CREATE AGGREGATE f(VARIADIC items anycompatiblearray)`) is deployed and read back, so `pg_proc.proargnames`, `\df`, and `document`
keep it. The names are not part of the aggregate's identity and are not compared, as a routine's parameter names are not; `DROP AGGREGATE` and
`OWNER TO` name the aggregate by its types alone.

## Changing one

An aggregate cannot be altered, so any change is a drop and a create.

- The objects PostgreSQL records as using it (a view, an index, a `CHECK`, a rule, a default) are taken off first and put back after.
- A function under it that has to be dropped and created again rebuilds it too.
- Removing one is a destructive change, so `publish --execute` refuses it without `--allow-destructive`.

## Comments

A comment on an aggregate is compared as a function's is, and changed in place with `COMMENT ON AGGREGATE`, without dropping the aggregate. When the
aggregate is dropped and created again, its comment is written again. `init` writes it after the `CREATE AGGREGATE`, and a comment the project does not
state is cleared, as a function's is. Either statement sets it, in any of the project's files, as PostgreSQL reads them:

```sql
COMMENT ON AGGREGATE app.total(integer) IS 'Sums the amounts.';
COMMENT ON AGGREGATE app.counted(*) IS 'Counts the rows.';                  -- (*) is the aggregate with no arguments
COMMENT ON AGGREGATE app.pick(float8 ORDER BY float8) IS 'An ordered set.'; -- or app.pick(float8, float8)
COMMENT ON FUNCTION app.total(integer) IS 'Sums the amounts.';              -- an aggregate is a function to COMMENT ON FUNCTION
```

`COMMENT ON FUNCTION app.total`, without an argument list, takes the schema's one function or aggregate of that name, as for a function (see
[comments](storage-partitioning-and-comments.md#comments)). As in PostgreSQL, `build` refuses `COMMENT ON AGGREGATE` naming a function, or
`COMMENT ON PROCEDURE` naming an aggregate. A comment naming an aggregate the project does not declare is a warning and is ignored.

## Privileges

A grant or revoke on an aggregate names it as a function (`GRANT EXECUTE ON FUNCTION app.ag(int) TO reader`, `REVOKE ALL ON FUNCTION app.ag(int) FROM
PUBLIC`), and is written after `CREATE AGGREGATE`, whatever order the files are in. When the aggregate is dropped and created again, its grants and revokes are
written again, so a revoke from `PUBLIC` still holds. `GRANT ... ON ALL FUNCTIONS IN SCHEMA`, which PostgreSQL applies to aggregates too, is written after
them, and covers them as it does in PostgreSQL (see [routine privileges](routine-privileges.md#aggregates)).

An aggregate's privileges are read back from the database in full, as a function's are: its grants to roles, and `PUBLIC`'s default `EXECUTE`. A project that
states them converges (`diff` reports nothing, a second `publish` does nothing), and `init` writes them in the aggregate's own file, after `CREATE
AGGREGATE`. `PUBLIC`'s default is handled as a routine's is (see [routine privileges](routine-privileges.md)):

- A `REVOKE ... FROM PUBLIC` on an aggregate the script creates takes nothing away and needs no `--allow-destructive`; on one that exists it is a revoke, and
  needs it.
- When the database has it revoked and the project does not, `publish` gives `PUBLIC` its `EXECUTE` back after a warning (it takes nothing away, so it needs
  no `--allow-destructive`), and the warning names the aggregate as a function with the statement that keeps it revoked. An aggregate is never described as
  `SECURITY DEFINER`: it has no such property, and `CREATE AGGREGATE` no such option.
- With `excludeGrants`, an aggregate that is dropped and created again gets back the privileges the database had on it.

## Not the project's, and limits

- The aggregates PostgreSQL ships and one an extension owns are left alone. When `schemas` is set, only the aggregates in one of those schemas are
  managed.
- `DROP AGGREGATE` and `ALTER AGGREGATE` are warned about and ignored, as `DROP FUNCTION` and `ALTER FUNCTION` are: a project states the aggregate as it
  should be. The exception is `ALTER AGGREGATE ... OWNER TO`, which sets its owner (see [Owners](owners.md)). Its privileges are read (see Privileges
  above, and [routine privileges](routine-privileges.md#aggregates)); `REVOKE ... ON ALL FUNCTIONS IN SCHEMA` is not modeled, as for functions.
- `document` does not list aggregates, so an aggregate's comment is not shown there.
- A hypothetical-set aggregate needs a function written in C, which hkmast does not deploy, so this kind is not tested against a server.

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
