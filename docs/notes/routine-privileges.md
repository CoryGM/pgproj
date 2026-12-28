# Privileges on functions and procedures

PostgreSQL gives `EXECUTE` on every new function and procedure to `PUBLIC`, every role. A project that says nothing about a routine's `PUBLIC` privilege
wants that default, as running its SQL on an empty database would give, and `diff` compares the routine that way. To take the default away, write the
`REVOKE` `pg_dump` writes:

```sql
CREATE FUNCTION app.close_books() RETURNS void
    LANGUAGE plpgsql SECURITY DEFINER AS $$ ... $$;
REVOKE ALL ON FUNCTION app.close_books() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION app.close_books() TO accounting;
```

`REVOKE EXECUTE` or `REVOKE ALL`, `ON FUNCTION`, `ON PROCEDURE` or `ON ROUTINE`, `FROM PUBLIC`: each is the same. Like the [type case](type-privileges.md),
it is one of the few `REVOKE`s hkmast reads; every other one is a warning and ignored, because a project states what it grants and hkmast revokes the rest.
Not read: `REVOKE ... ON ALL FUNCTIONS|PROCEDURES|ROUTINES IN SCHEMA`, and `REVOKE GRANT OPTION FOR`. A `REVOKE` that also names a role reads only its
`PUBLIC` part, and says so.

This matters most for a `SECURITY DEFINER` routine, which runs with its owner's privileges whoever calls it.

## Naming the routine without its argument types

As in PostgreSQL, a `GRANT` or `REVOKE` may name a routine without an argument list when it is the only routine of that name in its schema:
`GRANT EXECUTE ON FUNCTION app.close_books TO accounting` is the same grant as `... ON FUNCTION app.close_books() ...`, and for a function with arguments the
same as writing them. The routine may be in any of the project's files. As in PostgreSQL, `ON FUNCTION` looks among the schema's functions and aggregates
and `ON PROCEDURE` among its procedures, so a function and a procedure of the same name are not ambiguous: each statement finds the one of its kind. hkmast
refuses the statement (a `build` error), as PostgreSQL does, when two routines of that kind have the name, or when only a routine of the other kind has it.
A name the project does not declare at all, such as a routine an extension makes, is a warning and the statement is ignored: write its argument types. `f()`, with empty parentheses, is always the routine with no arguments.
Written without a schema too (`ON FUNCTION close_books`), it must be the only routine of its kind and name on the project's whole `searchPath`; one whose argument types a
routine in an earlier schema also has does not count. Before hkmast 0.5.0 a routine named
without an argument list was taken to be the one with no arguments, so `publish` failed (`function ... does not exist`) for one that has arguments.

An array argument may be written with any number of dimensions, since PostgreSQL has one array type for them: `f(integer[][])` is `f(integer[])`.

## Naming the routine without its schema

A routine written without a schema, but with its argument types, is the first along the project's `searchPath` with that name and those types, as in PostgreSQL:
`f(integer)` in a later schema is found when an earlier one has only `f(text)`. A type written without a schema is looked up along the path too. `COMMENT ON` and
`ALTER ... OWNER TO` find it the same way.

## What `publish` does

- **A routine the project creates** is created, then its `REVOKE` and grants are applied after it.
- **Taking `PUBLIC`'s default away from a routine that already exists** is a revoke: callers that relied on it stop working. It needs
  `--allow-destructive`. On a routine the script creates, it takes nothing away and needs nothing.
- **A routine `publish` drops and creates again** (a changed return type or argument list, say) gets its `REVOKE` and grants back. Before hkmast 0.3.0 it came
  back with `PUBLIC`'s `EXECUTE`, and `diff` reported no change. A routine changed with `CREATE OR REPLACE` keeps its privileges, as PostgreSQL keeps them.
- **Giving the default back**, when the database's routine has it revoked and the project does not, is `GRANT ... TO PUBLIC`. It takes nothing away, so it
  needs no consent, but it opens the routine to every role, so `publish` says so before anything runs, in words, with the statement that keeps it revoked:

  ```text
  WARNING: this publish gives PUBLIC privileges it does not have now. PUBLIC is every role, including roles created later:
  after this publish, every role has the privileges listed below. Read each one before you run it.

  PostgreSQL's default is given back, because the database has it revoked and the project does not revoke it:
    - function app.close_books() (SECURITY DEFINER: it runs with its owner's privileges, whoever calls it): every role can execute it.
        GRANT ALL PRIVILEGES ON FUNCTION "app"."close_books"() TO PUBLIC;
  To keep them revoked, add to the project:
        REVOKE ALL PRIVILEGES ON FUNCTION "app"."close_books"() FROM PUBLIC;
    hkmast init writes these REVOKE statements when it scaffolds a project from the database.

  If any of this is not what you want, do not run this publish.
  ```

  `--dry-run` shows the same warning.

**A project written before hkmast 0.3.0 cannot have said so.** If its database has routines with `PUBLIC`'s `EXECUTE` revoked, `diff` now reports each one,
and `publish` would give it back, after the warning. Add the `REVOKE` statements to the project first (the warning lists them, and `init` writes them), or
set `excludeGrants`.

## Default privileges

`ALTER DEFAULT PRIVILEGES REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC` (or `ON ROUTINES`, or `USAGE ON TYPES`) makes new routines (or types) without the default.
hkmast reads, deploys, and compares it, and `publish` writes it before the objects it covers. A routine or type the project does not revoke on its own is then
allowed either way: created under the rule it has no `PUBLIC` privilege, created before it it has the default, and neither is a difference. See [default
privileges](default-privileges.md#revoking-publics-default-for-new-objects).

## In the database and in `init`

A routine whose privileges were never changed has the default and nothing is written; one without `PUBLIC`'s `EXECUTE` is read as `REVOKE ALL ON
FUNCTION|PROCEDURE ... FROM PUBLIC`, which `init` writes in the routine's own file. With `excludeGrants`, a routine dropped and created again gets back the
privileges the database had ([excluding grants and owners](excluding-grants-and-owners.md)). An aggregate is read the same way (see below).

## `ON ROUTINE`

As in PostgreSQL, `GRANT` and `REVOKE ... ON ROUTINE` name a function, an aggregate, or a procedure. hkmast reads such a statement as the one written for that
routine's kind, so `GRANT EXECUTE ON ROUTINE app.tidy(integer) TO ops` on a procedure is the same grant as `... ON PROCEDURE app.tidy(integer) ...`. It is
deployed and read back in that form, and `diff` sees no change between the two spellings. One statement may name routines of different kinds. Without an
argument list the name must be unique among all three kinds, as PostgreSQL requires: a function and a procedure of the same name make
`ON ROUTINE app.h` a `build` error, where `ON FUNCTION app.h` and `ON PROCEDURE app.h` are not. A routine the project does not declare is a warning and
the statement is ignored, since its kind is not known: write `ON FUNCTION` or `ON PROCEDURE`. Before hkmast 0.5.0 every `ON ROUTINE` statement was
ignored, with a warning.

## Aggregates

PostgreSQL grants an aggregate as a function (`GRANT EXECUTE ON FUNCTION app.total(integer) TO reader`), and `GRANT ... ON ALL FUNCTIONS IN SCHEMA app`
covers the schema's aggregates as well as its functions, but not its procedures. hkmast reads it the same way, so such a grant is on each aggregate, `diff`
reports no difference once it is deployed, and a second `publish` has nothing to do. Before hkmast 0.4.0 the grant was applied to the functions only, and
what `diff` knew of who may run an aggregate did not match the database's. `GRANT ... ON ALL PROCEDURES IN SCHEMA` covers the schema's procedures, and
`ON ALL ROUTINES IN SCHEMA` its functions, aggregates, and procedures, as in PostgreSQL; each is written after the routines it covers. Before hkmast 0.5.0
both were warned about and ignored. `ALTER DEFAULT PRIVILEGES ... ON FUNCTIONS` (or `ON ROUTINES`) applies to the aggregates and procedures created
afterwards.

An aggregate's `REVOKE ALL ON FUNCTION app.total(integer) FROM PUBLIC` (an aggregate is a function to `REVOKE` too) is read from the database as a function's
is, and everything above applies to it: `diff` compares it, a revoke on an aggregate the script creates needs no `--allow-destructive` and one on an aggregate
that exists does, the default given back is `GRANT ... TO PUBLIC` after the warning, an aggregate dropped and created again gets its revoke and grants back,
and `init` writes them in the aggregate's file. The warning does not call an aggregate `SECURITY DEFINER`, which it cannot be. Before hkmast 0.4.0 the revoke
was not read, so `diff` reported it on every run and `publish` wrote it again, with `--allow-destructive`, every time. See [aggregates](aggregates.md#privileges).

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
