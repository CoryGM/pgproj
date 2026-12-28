# Function calls

Function calls (in a column default, `CHECK`, an index, a view, a rule, a policy's `USING` and `WITH CHECK`, a trigger's `WHEN`, a trigger's or an event trigger's `EXECUTE FUNCTION`, or the functions a cast, an operator or an aggregate names) are resolved against the project's own functions and PostgreSQL's built-in functions; a call that resolves to neither is reported as "references missing function". When several objects call the same missing function and it is a warning, `build`, `diff`, and `publish` write one warning for it, with how many objects call it and the first three (`4 objects reference missing function 'uuid_generate_v1': Column 'public.t.a', ...`), instead of one per object. A trigger function from a contrib extension (`moddatetime`) is such a call; `tsvector_update_trigger` and `suppress_redundant_updates_trigger` are PostgreSQL's own and are never reported. A function an extension provides (`uuid_generate_v4()`, `crypt()`, and so on) is not individually known — there is no per-extension member list — so a call to one is still unresolved: it is an error, refusing `build`, when the project declares no extension at all (so a genuine typo in a project function's own name is caught); it is a warning, and `build` succeeds, when the project declares any extension (`CREATE EXTENSION ...`), because that call may well be one of the extension's own functions. The tradeoff of the warning case is that a real typo in a project function's own name is no longer caught once any extension is declared, since hkmast cannot tell the two apart.

## The function a cast, an operator, an aggregate, or a trigger runs

Written without a schema, it is found along the project's `searchPath` by its name and argument types together, as PostgreSQL finds it: a cast's by the types it is written
with, an operator's by its operands, a trigger's and an event trigger's by having none, and an aggregate's by its state and argument types, or a function that accepts them,
such as one with `anyelement` parameters. A function of the same name for other types, in an earlier schema, is passed over. When the project declares none with those types,
the first of that name is taken, unless PostgreSQL has a function of that name.

A cast's function may be written without argument types (`WITH FUNCTION public.f`), as in PostgreSQL, when it is the only function of that name in its schema or, written
without a schema too, on the whole `searchPath`. `build` reports an error when it is not. `f()`, with empty parentheses, is always the function with no arguments. For a function
the project does not declare, such as an extension's, `diff` compares the name alone, since its argument types are not known.

## Sequences named in a string

`nextval('q')`, `currval('q')`, `setval('q', ...)` and a `'q'::regclass` literal name their object in a string, which PostgreSQL looks up when the statement that holds it is created: a qualified name in its schema, an unqualified one in the first schema of the search path that has it (the project's `searchPath`, `public` by default; the schema of the object that holds the name is not looked in). `build` reads these in a column default or generation expression, a partition key, a view, a `CHECK` or exclusion constraint, an index, a domain, a policy, a trigger's `WHEN`, a rule, a statistics object, a routine's parameter default, and the body of a `LANGUAGE sql` routine (a PL/pgSQL body is looked up only when it runs, so it is not read). A name that is not found is reported as "references missing sequence" (for a `::regclass` literal, which may name a table, a view or an index too, "references missing relation"), with the severity of any other missing reference: a warning when the project lists no `schemas`, an error when it does, unless the name is qualified to a schema outside them (then a warning). A `::regclass` literal is a warning too, whatever `schemas` says, when the project declares an extension, since the relation may be the extension's. A relation in `pg_catalog` or `information_schema` and a name starting `pg_` are never reported. The sequence a serial or identity column creates is a project sequence, so `nextval('t_id_seq')` finds it.

## A default whose function reads its own table

`CREATE TABLE t (a int DEFAULT f())` where `f` reads `t` (itself, or through a view or another function) has no order in which each object is created whole. `publish` creates the table without the default, then the function, and then runs `ALTER TABLE t ALTER COLUMN a SET DEFAULT f()`. When both are dropped, the default is taken off first.

- A column **added** to a table the database already has keeps its default in `ADD COLUMN`, so the rows already there get it; the function is created first. When the function's body names the new column (or selects `*`), that is impossible: the column is added without the default, which is set last, so the rows already there have `NULL` in it (and a `NOT NULL` column fails on a table with rows).
- A generated column or a partition key that calls such a function is still a dependency cycle, since it is part of `CREATE TABLE`.

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
