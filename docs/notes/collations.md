# Collations

Collations are modeled:

```sql
CREATE COLLATION name (PROVIDER = ..., LOCALE = ..., ...);
```

A libc collation is written with `LOCALE`, or with `LC_COLLATE` and `LC_CTYPE`; an ICU collation with `LOCALE`, with `DETERMINISTIC = false` and, on
PostgreSQL 16 and later, `RULES`. Write the collation as `schema.name` in a column or index (`COLLATE app.ci`). `init` writes each one to
`Schema/<schema>/Collation/<name>.sql`.

## Order and comparing

A collation is deployed before the columns, index keys, composite type fields, domains, and range types that name it, whatever order the files are in,
and read back from `pg_collation`. The same holds for a collation named inside an expression, anywhere in it: an index key written as an expression
(`((n COLLATE app.ci))`, `(lower(n COLLATE app.ci))`), a partial index's `WHERE`, a `CHECK`, a column's `DEFAULT` or generation expression, a domain's
`CHECK`, a view's or rule's query, a SQL routine's body, a policy, a trigger's `WHEN`, an extended statistics expression, and a publication's row filter;
and for a partition key's and an exclusion constraint element's `COLLATE` (`PARTITION BY LIST (n COLLATE app.ci)`,
`EXCLUDE USING btree (n COLLATE app.ci WITH =)`). Each of those is created after the collation and dropped before it. An
unqualified name (`COLLATE ci`) is found along the project's `searchPath`, as PostgreSQL finds it.

A few places are not read for collations yet, so a project collation named only there is not ordered: an exclusion constraint's `WHERE`, a partition key written as an expression (`PARTITION BY RANGE ((lower(n COLLATE app.ci)))`), and a domain's `DEFAULT`. Create such a
collation in an earlier deployment.

- What a column, domain, index key, exclusion element, partition key or composite field names is compared as PostgreSQL resolves the name: exactly,
  so `app."CI"` and `app.ci` are two collations, and an unqualified name is the collation the `searchPath` finds (for a tenant template's schema, its
  own path). A name the project does not declare, such as a built-in, is the same as that name in `pg_catalog` or in a schema on the path, so `"C"` is
  `pg_catalog."C"`, and a `public` collation the database reports without its schema is the project's `public.ci`. A composite field's collation is
  resolved the same way, except that an unqualified name the project does not declare is taken to be the one in `public` or `pg_catalog`.
- PostgreSQL looks in `pg_catalog` before the search path unless the path names it. A project collation that shadows a built-in's name (a
  `public.ucs_basic`, say) and is written unqualified is taken to be the project's, while PostgreSQL uses the built-in, so `diff` reports a change on
  every run. Write such a collation with its schema, or give it a name of its own.
- An ICU locale is compared as a language tag: `en_US` and `en-us` are one locale.
- An ICU collation on the root locale may be written with an empty locale, `LOCALE = ''`, which is how `pg_dump` writes it before PostgreSQL 16 (16 and
  later print `und`). It is deployed as written, since PostgreSQL 14 and 15 refuse an ICU collation that states no locale at all; `init` writes the
  empty locale for a collation read that way; and `''` and `und` are the same locale to the comparison.
- `VERSION` is not modeled: the server records it.

## Changing a column's collation

A column whose collation changes is altered to its type with the new one, `ALTER TABLE ... ALTER COLUMN ... TYPE <type> COLLATE <collation>`; a column
the project gives no collation goes back to its type's default. PostgreSQL keeps the rows and builds the column's indexes again under an
`ACCESS EXCLUSIVE` lock, which `publish` names among the [lock warnings](locks.md). It refuses the change while a view uses the column, so a view is
dropped and created again around it, as it is around a type change. A type change keeps the collation the project states. A partition's column
is changed by its parent's `ALTER`, which PostgreSQL carries to every partition. A column in a partition key cannot be altered, so `publish --execute`
stops and names it.

## Changing one

A collation cannot be altered.

- A change to one nothing uses is a drop and a create.
- A change to one that something uses (a column, an index, a range type, or an object whose expression names it, such as a view or a `CHECK`) is not
  carried out, because PostgreSQL refuses to drop it: `publish --execute` stops and names the collation. Create it under a new name, move what uses it, and drop the old one.
- A removed collation is dropped. That is not a destructive change, since a collation holds no data, and PostgreSQL itself refuses while anything uses
  it.
- Its owner (`ALTER COLLATION ... OWNER TO`) and comment (`COMMENT ON COLLATION`) are modeled like any other object's, and written beside it by `init`.
  A comment-only change is a `COMMENT ON`; it does not drop a collation that something uses.

## Not the project's, and not modeled

- The collations PostgreSQL ships, the ones it imports from the operating system, and one an extension owns are left alone. When `schemas` is set, only
  the collations in one of those schemas are managed.
- `CREATE COLLATION ... FROM` and the other `ALTER COLLATION` forms are warned about and ignored.

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
