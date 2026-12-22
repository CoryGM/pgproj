# Dependent objects

PostgreSQL won't change a column's type, or drop a column, while a view, a policy, a trigger (its `WHEN` or `UPDATE OF`), or a `BEGIN ATOMIC` routine
uses it. `publish` reads from the database which of these use each column, drops the ones in the way of a change (and the views built on them) before
it, and recreates them from the project after it, with a comment in the script saying why.

- **Grants and owners are kept.** Each recreated object keeps its grants and, when another role owned it, its owner. A dropped and recreated object of
  any kind keeps its grants (with `excludeGrants`, the privileges the database had).
- **What the project does not have is refused.** A view in the way that the project doesn't define (another project's, outside `schemas`) makes
  `publish` refuse before anything runs, naming it.
- **A materialized view is recomputed** when it is recreated this way, so the change needs `--allow-destructive`.
- **What hangs on a recreated view comes back.** PostgreSQL drops a view's triggers (`INSTEAD OF`) and rules with it, and a materialized view's
  indexes and extended statistics. Each one the project keeps is dropped first and created again after the view, with its comment and owner; a
  comment on a rule is not modeled, so it is not put back. The same holds for a view dropped and created again because its own columns change (below).
- **A generated column in the way is refused**, since PostgreSQL 16 can't change one in place: remove it in one publish, make the change, and add it back
  in the next. That holds when the generated column changes type in the same publish too; one whose expression changes, that becomes ordinary, or that the
  publish drops is out of the way ([generated columns](generated-columns.md)).

## Expressions on a column whose type changes

PostgreSQL carries a `CHECK`, an index predicate, or an expression over to a column's new type by adding casts to the old one (`(total)::numeric >= (0)::numeric`
after `numeric` to `bigint`), and refuses the change when the expression does not fit (`LIKE` on a column that becomes `integer`). So when a column's type changes,
`publish` drops first, and creates again from the project after:

- each `CHECK` that uses the column (added `NOT VALID` and then validated, which reads the whole table);
- each index, exclusion constraint, and extended statistics object with a predicate or an expression on it.

A plain index or key is PostgreSQL's to rebuild, and a change of length or precision alone (`varchar(10)` to `varchar(20)`) leaves them all.

## A column's default

When a column's type changes, PostgreSQL converts the column's default to the new type too, and refuses the change when it has no automatic cast for
it (`text DEFAULT 'happy'` to an enum: `default for column "c" cannot be cast automatically to type mood`). So whenever a column's type changes and the
database's column has a default, `publish` drops the default before the change and sets the project's after it:

```sql
ALTER TABLE "app"."visits" ALTER COLUMN "mood" DROP DEFAULT;
ALTER TABLE "app"."visits" ALTER COLUMN "mood" TYPE app.mood USING "mood"::app.mood;
ALTER TABLE "app"."visits" ALTER COLUMN "mood" SET DEFAULT 'happy';
```

- The project's default is set even when it is the one the database had (`integer DEFAULT 0` to `bigint DEFAULT 0`), and none is set when the
  project's column has none.
- A serial column keeps its `nextval(...)` default this way. An identity column has no default, and a domain's own default is the domain's, so neither is
  touched.

## A function or procedure that has to be dropped

A function or procedure whose return type or arguments change can only be changed by dropping it. Everything the database records as using it is taken
out of the way first and put back after:

- a view, index, trigger, policy, or `CHECK` is dropped and recreated (a `CHECK` is re-added `NOT VALID` and then validated);
- a column default or a domain's `CHECK` is detached and reattached, unless its table or domain is dropped in the same publish, which takes it along;
- an operator or an aggregate built on it is dropped and recreated ([aggregates](aggregates.md)).

The routine keeps its grants and owner. Something else that uses it and that pgproj cannot recreate, such as a cast, makes `publish` refuse, naming it.

## A key that foreign keys reference

A primary key, unique constraint, or unique index is dropped and created again for most changes (`INCLUDE` columns, `NULLS NOT DISTINCT`, its
columns), and PostgreSQL refuses to drop one while a foreign key references it. `publish` drops each foreign key of the project that references it first
and adds it back after it, as the project writes it: with its `MATCH`, `ON DELETE`/`ON UPDATE` actions, `DEFERRABLE` setting, and comment, and `NOT VALID`
only when the project writes it so. A foreign key the project removes is dropped before the key.

- **The foreign key is validated again.** Adding it back checks every row of its table against the key, under a `SHARE ROW EXCLUSIVE` lock on both
  tables until the publish commits; on a large table that takes time.
- **Disabled internal triggers stay disabled.** The foreign key comes back with new internal triggers, so a table whose internal triggers the project
  disables (`ALTER TABLE ... DISABLE TRIGGER ALL`) has them disabled again at the end of the script, which needs `--allow-superuser-statements`.
- **A foreign key pgproj does not know is not handled:** one on a table outside `schemas`, or another project's, still makes PostgreSQL refuse the drop
  (`2BP01`), and the publish is rolled back.

## A view whose columns change

- A view whose output columns change in a way `CREATE OR REPLACE VIEW` can't make (a column removed, reordered, or retyped, or two columns trading names)
  is dropped and created again, with the views built on it.
- A view that only gains columns at the end is replaced in place.
- A view whose columns are only renamed, as when it selects a table column the project renames, keeps its place too: `publish` renames them with
  `ALTER VIEW ... RENAME COLUMN` and then replaces it, so what is built on it, and its grants and comments, stay.
- The order follows what the database records, not only the project: a view that uses the changing view in the database is dropped before it, even when
  the project's version of that view no longer uses it.

## Drops that wait for what uses the object in the database

- **A table or view that becomes another kind of object** (a table replaced by a view of the same name): the views built on it in the database are dropped
  before it and created again after the new object, as for a view whose columns change.
- **A type dropped and created again** (an enum that loses a label) whose column the project moves to another type: the column is changed first, and the
  type is dropped and created again after it, so the column's values are kept.
- **A table dropped whose index's name the project gives to a new table** (table `b` with index `x`, and a new table `x` with index `b`): the index goes
  with its table.

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
