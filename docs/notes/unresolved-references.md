# References build cannot resolve

A table/type/function/column reference `build` cannot resolve anywhere in the project ("references missing table/type/function/column") is an error, refusing `build`, unless it is schema-qualified to a schema outside the project's `schemas` list (see [`hkmast.json.md`](../../hkmast.json.md)) — that case is a warning instead, since the reference most likely belongs to a schema another project owns rather than a typo. When `schemas` is empty or omitted (the default), there is no explicit boundary to check a reference's schema against at all, so *every* otherwise-unresolvable reference is a warning; populating `schemas` makes checking strict again for the schemas actually listed.

An index or constraint on a table the project does not have is not deployed. When the database has the table, and the publish removes it as no longer in the project, the index or constraint is dropped with it.

A table's `LIKE` source is one of these references. Since the table's columns come from it, `diff` and `publish` read such a source from the database, so the table is compared with the columns PostgreSQL gave it ([tables written with `LIKE`](table-like.md)).

A column named in a column's `DEFAULT` is always an error, whatever `schemas` says and whether or not the column exists: PostgreSQL does not allow a column
reference in a `DEFAULT` at all. A generated column (`GENERATED ALWAYS AS (...)`) may name other columns of its table.

A name in a PL/pgSQL body that the project does not define is only ever a warning: [PL/pgSQL bodies](plpgsql-bodies.md).

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
