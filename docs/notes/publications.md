# Publications

Logical replication publications are modeled:

```sql
CREATE PUBLICATION name
    [FOR ALL TABLES | FOR TABLE t [(columns)] [WHERE (filter)], ... | FOR TABLES IN SCHEMA s, ...]
    [WITH (publish = ..., publish_via_partition_root = ..., publish_generated_columns = ...)];
```

A publication belongs to no schema; its name is its identity. A table written without a schema, here or in `ALTER PUBLICATION`, is found along the project's
`searchPath`. The publication is deployed after the tables it names, and `init` writes each one to
`Publication/<name>.sql`.

## Comparing and changing

It is read back from `pg_publication` and compared by whether it is `FOR ALL TABLES`, its options, its schemas, and its tables with their column lists
(a set) and row filters.

- PostgreSQL prints a row filter its own way (`(n > 0)`, `flag = 'Y'::bpchar` on a `char(1)` column, `d = '2024-01-01'::date`, `SIMILAR TO` as
  `~ similar_to_escape(...)`), so `diff` and `publish` have the server render the project's filter too, on a scratch copy of the table in a scratch
  publication that is always rolled back, and compare the two renderings ([how](views.md), [locks](locks.md#locks-diff-takes)). When it cannot be
  rendered (the connecting role may not create a table in the table's schema, or a publication), the filter is compared in a form built from its parse
  tree, which ignores parentheses and spacing but not a cast PostgreSQL adds to a `char`, `date`, or other typed constant. The case of a string literal or a quoted
  name is part of the filter: `WHERE (status = 'active')` becoming `'Active'`, or `flag` becoming `"Flag"` (another column), is a change. So is a cast that
  changes the result, as in `(a / 2::numeric) = 0` against `a / 2 = 0`, while the `(0)::numeric` PostgreSQL adds to `x > 0` on a `numeric` column is not.
- An option the project leaves out and PostgreSQL defaults is not a difference.
- A modified publication is changed in place with `ALTER PUBLICATION` (its options, its tables, its schemas), so nothing is dropped and subscribers see
  no gap. Only a change to `FOR ALL TABLES`, which cannot be altered into or out of, is a drop and a create.
- Removing one is a destructive change, since its subscribers stop receiving, so `publish --execute` refuses it without `--allow-destructive`.

PostgreSQL does not allow a column list in a publication that also has `TABLES IN SCHEMA`.

## Row filters

PostgreSQL 15 and later accept only a simple expression in a table's `WHERE`, and `build` reports what the server would refuse at `publish` (error
`0A000 invalid publication WHERE expression`; checked on 15 to 18, which agree). Each message names the publication, the table, and the element:

| In the filter | Refused |
| --- | --- |
| a column of a user-defined type | an enum, a domain, a composite, an extension's type (`citext`), or an array of one, even in `IS NOT NULL` |
| a cast | to such a type |
| a function | any project function, immutable or not; an extension's function; a built-in that is not immutable (`now()`, `random()`, `nextval()`, ...); `current_date`, `current_timestamp` and the other value functions |
| an operator | one the project defines (`OPERATOR(app.===)`) |
| a collation | one the project defines, named with `COLLATE` or the collation of a column the filter reads |
| a column | a system column (`ctid`, `xmin`, `xmax`, `cmin`, `cmax`, `tableoid`) |
| other | a subquery, an aggregate (`count(*)`), a window function |

A column of a user-defined type that the filter does not read is no problem. Built-in types, operators, collations (`COLLATE "C"`), and immutable built-in
functions (`abs`, `lower`) are accepted.

What the check cannot decide is left to the server, which still refuses it at `publish`: a built-in function that is stable and not in hkmast's list
of known ones (`to_char(timestamptz, text)`, a cast of `timestamptz` to `date`), and a cast that PostgreSQL does through text (`n::text`). A function or
type that is neither built in nor declared by the project (an extension's, or a typo) is a warning, and an error only when the project lists `schemas`
that include its schema and declares no extension, as a missing function is.

### Row filters and the replica identity

When a publication publishes `UPDATE` or `DELETE` (the default), every column of a table's row filter must be in the table's replica identity: the primary
key, the columns of the index named by `REPLICA IDENTITY USING INDEX`, or all columns with `REPLICA IDENTITY FULL`. PostgreSQL 15 to 18 do not check this when
the publication or the identity is created or altered, in any order. They fail the table's own `UPDATE` (`42P10 cannot update table "t"`) or `DELETE`
(`cannot delete from table "t"`) afterwards, and only the commands the publication publishes (`publish = 'insert'` is never affected). So `publish` succeeds and
the application breaks, and `build` warns, naming the publication, the table, and the column. A table with no primary key, or with `REPLICA IDENTITY NOTHING`,
has no column the filter may use (see below). Fix it by filtering on identity columns, stating `ALTER TABLE ... REPLICA IDENTITY FULL` or `USING INDEX`, or leaving `update`
and `delete` out of `publish`. Partitioned tables and partitions are not checked: the rule depends on `publish_via_partition_root` and on each partition's own identity.

### Tables with no replica identity key

A table with no primary key and the default identity, or with `REPLICA IDENTITY NOTHING`, fails every `UPDATE` and `DELETE` that the publication publishes, with
or without a row filter (`55000 cannot update table "t" because it does not have a replica identity and publishes updates`; with a filter, `42P10` as above).
`build` warns, naming the publication and the table, for each table the publication covers: those of `FOR TABLE`, every table of the project in the schemas of
`FOR TABLES IN SCHEMA`, and every table of the project for `FOR ALL TABLES`. An unlogged or foreign table is not published and is left out. `FULL`, `USING INDEX`,
and a primary key are quiet, as is a publication whose `publish` option leaves out `update` and `delete`. When a keyless table also has a row filter, this is the one
warning for it. Partitioned tables and partitions are skipped here as for the filters: whether a partition's identity or the root's applies depends on
`publish_via_partition_root`. Fix it with a primary key, `ALTER TABLE ... REPLICA IDENTITY FULL` or `USING INDEX`, or a `publish` option without `update` and `delete`.

## `ALTER PUBLICATION` in project SQL

`pg_dump` writes a publication as an empty `CREATE PUBLICATION` and one `ADD TABLE` for each table, so these are applied to the publication of that name,
in any file:

- `ALTER PUBLICATION name ADD { TABLE ... | TABLES IN SCHEMA ... }` appends tables and schemas;
- `ALTER PUBLICATION name DROP ...` removes them;
- `ALTER PUBLICATION name SET ...` replaces them;
- `ALTER PUBLICATION name SET (...)` changes the options.

One for a publication the project does not declare is a warning.

## Scope and limits

- A publication an extension owns is left alone. When `schemas` is set, a publication is managed when a table or schema it names is in one of those
  schemas, or when it names nothing.
- `DROP PUBLICATION` and `COMMENT ON PUBLICATION` are warned about and ignored, and a publication's comment is not read. Its owner is: see
  [Owners](owners.md).

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
