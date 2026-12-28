# Storage, partitioning, and comments

These are supported:

- **Storage:** a table's storage parameters, a materialized view's ([views](views.md)), an index's, and those of a primary key's, unique constraint's,
  or exclusion constraint's index (`WITH (fillfactor = 70)`); `UNLOGGED`; `TABLESPACE`; a table's `USING` access method; a column's `STORAGE` and
  `COMPRESSION`; a sequence's `UNLOGGED`.
- **Partitioning:** `PARTITION BY` and `PARTITION OF`.
- **Comments** on schemas, tables, columns (of a table, a view, a materialized view, or a composite type), table constraints, triggers, row-level
  security policies, views, materialized views, indexes, sequences, types (a domain's too, set with `COMMENT ON TYPE` or `COMMENT ON DOMAIN`),
  extensions, functions, procedures, aggregates, collations, extended statistics, and text search dictionaries and configurations. A comment on any other kind is
  reported as not modeled.

[What is supported](supported-objects.md) lists every object kind.

## Storage

**A table's `USING` access method** (and a materialized view's, see [views](views.md)) is deployed as written and compared only when the project states
one, since the default is the server's `default_table_access_method`. A change is made in place with `ALTER TABLE ... SET ACCESS METHOD`, which
rewrites the table; `init` writes it only when it isn't the default.

**A column's `STORAGE` and `COMPRESSION`** in `CREATE TABLE` (`a text STORAGE main COMPRESSION lz4`) are deployed as written and compared only when the
project states them:

- `STORAGE default` (the type's storage) is not compared, and `COMPRESSION default` means the column has none of its own.
- A change is made in place with `ALTER TABLE ... ALTER COLUMN ... SET STORAGE` or `SET COMPRESSION`, which leave the rows already stored as they are.
- `init` writes a storage only when it isn't the type's.
- The `ALTER TABLE ... SET STORAGE` and `SET COMPRESSION` statements in a project are still reported as not modeled.

**An index's storage parameters**, and those of a key or exclusion constraint's index, are compared as a list of `name=value`: the order, the spacing
around `=`, and the quotes PostgreSQL prints around a value (`fillfactor='70'`) are not differences. A change is made in place with
`ALTER INDEX ... SET (...)` and `ALTER INDEX ... RESET (...)`, which keeps the index (a constraint's index has the constraint's name); a new `fillfactor`
applies to pages written from then on, not to the existing ones. A parameter set on the database's index that the project does not state is reset.

**A sequence's `UNLOGGED`** (`CREATE UNLOGGED SEQUENCE`) is deployed, compared, and changed in place with `ALTER SEQUENCE ... SET LOGGED | UNLOGGED`;
a serial's or an identity's sequence on an unlogged table is unlogged, as PostgreSQL makes it.

## Partitioning

**A key column's name** is written with the quotes it needs: `PARTITION BY LIST ("Code")` is deployed as `("Code")`, not `(Code)`, which PostgreSQL would read as the
column `code`. The same holds for a name with a space or a reserved word (`"order"`), and for a sub-partitioned partition's key.

**A partition key column** keeps its `COLLATE` and operator class (`PARTITION BY LIST (c COLLATE "C")`, `PARTITION BY RANGE (a text_pattern_ops)`),
deployed as written and compared element by element: the database's `pg_catalog."C"` is the project's `"C"`, an operator class is compared when the
project states one, and a class in `pg_catalog` or `public` is the same with or without its schema. A key written with an expression keeps its `COLLATE`
as part of the expression's text.

**A key written with an expression** (`PARTITION BY LIST ((lower(name)))`, `RANGE (date_trunc('month', ts))`) is deployed as written and compared as
PostgreSQL stores it: `diff` and `publish` put the project's key on a temporary copy of the database's table, in a transaction that is always rolled
back, and compare what `pg_get_partkeydef` prints for both (see [Locks `diff` takes](locks.md#locks-diff-takes)). So the parentheses PostgreSQL adds or
drops, the case of a function name, spacing, and the cast it gives a constant (`'month'::text`, `'english'::regconfig`) are no change, while another
expression, collation, or operator class is. When the server cannot render the project's key (it uses something the database does not have yet, or the
table's lock is not granted in time), each expression is compared by its parsed form, which sees the same spellings as one, but not a key PostgreSQL
stores as a column (`((name))`) or a `COLLATE` it moves out of the expression: those read as changed until the key can be rendered. A changed key has no
`ALTER`: `publish` refuses it, as before.

**A partition's element list** gives the columns it takes from its parent options of its own, and constraints:

```sql
CREATE TABLE child PARTITION OF parent (
    b WITH OPTIONS DEFAULT 5,
    a CONSTRAINT child_an NOT NULL,
    CONSTRAINT child_ck CHECK (b > 0)
) FOR VALUES ...;
```

- The list is deployed as written, in the partition's `CREATE TABLE`, and what it states is in the model: a column's default and NOT NULL (with its
  name) are the partition's own, as a child's default set with `ALTER TABLE ONLY` is ([`ALTER TABLE` in project SQL](alter-table.md)), and a constraint
  is the partition's like any other; it is not created a second time.
- Once the partition exists, a change to the list is made in place (`ALTER COLUMN ... SET DEFAULT`, a dropped and added constraint).
- A column is added to, dropped from, or renamed on the partitioned table, and PostgreSQL carries the change to its partitions. A partition that lists its
  own columns and is attached needs the same edit in the project; a rename is stated once, on the partitioned table. What a partition states for an added
  column (its own default, a comment, a name for its [NOT NULL](not-null.md)) is set on the partition.
- A partition's own default, or its having none (a partition attached with its own columns), stays when the parent's default changes. PostgreSQL carries
  the parent's `SET DEFAULT` or `DROP DEFAULT` down to every partition, so `publish` puts the partition's own back at the end of the script. The same
  goes for an `INHERITS` child.
- A NOT NULL written as a table constraint in the list, `CONSTRAINT n NOT NULL col`, is a form only PostgreSQL 18 accepts, so `publish --execute`
  refuses it on an older server and names it; the column form, `col CONSTRAINT n NOT NULL`, is accepted by every supported version.
- An option for a column the parent does not have is a warning.
- A NOT NULL written in the list is the partition's own constraint, while one a partition takes from its parent is inherited; the two are not told
  apart.

`init` does not write this form back for a default or a named NOT NULL: it writes `ALTER TABLE ONLY ... SET DEFAULT`, and on PostgreSQL 18 a partition
with its own NOT NULL names is created with its columns and attached ([`NOT NULL`](not-null.md)). A partition column that is NOT NULL while its parent's
is not is written in the list (`PARTITION OF parent (a NOT NULL)`), since before PostgreSQL 18 nothing else says so.

**A partition made first and attached** (`CREATE TABLE p1 (...)`, then `ALTER TABLE p ATTACH PARTITION p1 ...`) must have its parent's columns, as PostgreSQL
requires: no column the parent lacks and none missing, each of the same type (by any of its names: `int4` is `integer`) and collation, NOT NULL where the
parent's column is, generated where the parent's is and of the same kind (`STORED` or `VIRTUAL`; the expression may differ), and none an identity. The
order may differ. Otherwise `build` reports an error, as PostgreSQL refuses the attach. The project's files have no order between them, so two things the
parent may get after the attach, which PostgreSQL then adds to its partitions, are not required of the partition, which gets them as on the server: a column
added by `ALTER TABLE ... ADD COLUMN` (at the end) and a NOT NULL constraint of the parent's own (`CONSTRAINT n NOT NULL b`, in the table or by `ALTER TABLE`;
under the parent's name). A NOT NULL in the parent column's definition is required.

It must also have each CHECK constraint of its parent's `CREATE TABLE`, under the same name (an unnamed one's is the name PostgreSQL gives it, `p_c_check`):
`build` reports an error when it lacks one. One added to the parent by `ALTER TABLE` is not required, for the same reason. A CHECK of any partition with the
name of its parent's must be the same: an error otherwise, and for one that is `NO INHERIT`, or `NOT ENFORCED` where the parent's is enforced.

A CHECK a partition repeats from its parent, in its own `CREATE TABLE` or in a `PARTITION OF` list, is the parent's: PostgreSQL merges the two, so `diff` doesn't
count it as the partition's own.

A partition with its own column order, or its own name for a NOT NULL constraint, is deployed as a table and then attached. Its `CREATE TABLE` has each CHECK its
parent has at that point, which PostgreSQL wants before it attaches a table; one the parent gets later in the script reaches the partition from it.

**An index `ON ONLY` a partitioned table** (`CREATE INDEX p_a ON ONLY p (a)`) is deployed as written: PostgreSQL makes it on the parent alone, builds
nothing, and leaves it `INVALID` until an index of each partition is attached to it.

**A partition's index attached to its partitioned table's index** (`ALTER INDEX p_a ATTACH PARTITION p1_a_idx`, as `pg_dump` writes it) is its own object,
deployed as written, whatever its name:

- The `pg_dump` form (the parent's index `ON ONLY`, each partition's index, and the attaches) is created in that order: the parent's index after the
  partitions, each partition's index after it, then attached. The parent's index is then valid, and it is the same index as one created whole: `diff`
  reports nothing between the two.
- A partial attach (some partition has no index attached) is deployed as written too, and the parent's index stays invalid; `build` and `publish` warn,
  naming the partitions left without an index. Before G-414 such an index was created whole instead.
- A partition's index attached to a parent created whole (without `ONLY`) is created first, and the parent's `CREATE INDEX` adopts it.
- Two whole indexes on one partitioned table that PostgreSQL finds equivalent (the same but for key order, `ASC`/`DESC` or `NULLS FIRST`/`LAST`, which
  PostgreSQL does not compare when it adopts or attaches an index; or the same index twice) are created `ON ONLY` the table instead, so neither can
  adopt the other's partition index: each partition's index the project declares is attached to its parent by name, and each partition without one gets
  an index created without a name, which PostgreSQL names as it names a clone, attached to the parent (`ON ONLY` a sub-partitioned partition, with its
  own partitions given theirs). The script does this in a `DO` block, since the names are PostgreSQL's. A tree the database has attached the wrong way
  (as `publish` before G-423 could leave it) is built again: both parents are dropped, with their partitions' indexes, and created so; the script says
  why. Under `--concurrently`, such an index on a table the database has is built partition by partition after the commit, as any new index on a
  partitioned table is. Tables with a foreign partition are left as before (a foreign table takes no index, so an index `ON ONLY` the table could not be made valid).
- A partition's index equivalent to a whole parent index and attached to nothing (an extra index on a leaf, or one `ON ONLY` a sub-partitioned
  partition) is left apart, as written: it is created after the parent's index. Created first, PostgreSQL's `CREATE INDEX` on the parent would adopt
  it as the parent's index on that partition, leaving the parent invalid and the partitions below without an index. One the database has is dropped
  before a parent index the publish creates and created again after it; the script says why (under `--concurrently` the drop stays in the
  transaction and the index is built again concurrently after it, [locks](locks.md)). Before G-422 the parent adopted it.
- A sub-partitioned table's indexes are a chain: the middle index `ON ONLY` its own table, attached to the top one, with the leaves' indexes attached to it.
- A partition's index the project does not name, under a parent index it has, is left alone: it is the one PostgreSQL made, or one the database has.
  A plain `CREATE INDEX` on a partitioned table stays one object, and PostgreSQL makes the partitions' indexes.
- `build` refuses an attach PostgreSQL would refuse: a partition's index not equivalent to the parent's (its keys, by column name or expression, its
  predicate, access method, uniqueness, `INCLUDE` columns, operator classes, collations), one on a table that is not a partition of the parent's table,
  one that names an index the project does not declare, and two indexes of one partition attached to one parent. Keys are compared as PostgreSQL stores
  them: a column under a `COLLATE` in parentheses (`((b COLLATE "C"))`) is the column `b` with collation `C`, so it matches `(b COLLATE "C")`, and a
  column key's collation counts when only one side states it (`(b)` and `(b COLLATE "C")` differ, unless `C` is the column's own). An expression's
  collation is compared only when both sides state it: hkmast does not work out the collation an expression has without one.
- A live index the project names otherwise, under the same parent and on the same partition, is renamed in place (`ALTER INDEX ... RENAME`). A live
  index the project attaches is attached in place (or, when the publish creates its parent whole, adopted by it). One the database has attached to
  another parent that the publish keeps is refused: PostgreSQL cannot detach a partition's index. When that parent is dropped or rebuilt, the index goes
  with it and is created again under its new parent; when the two parents are equivalent (above), the parent it is attached to is rebuilt so. One the project writes on its own, where the database has it attached, is no change.
- A live attached index is never dropped on its own (PostgreSQL refuses it): it goes with its parent or its partition, and one the project keeps is
  created again after a parent dropped above. One the project changes so that it must be built again takes its parent with it.
- A partition the publish creates under an existing parent index gets its index from PostgreSQL, a clone of each parent index; the one the project
  declares is found in the catalog by the index it is attached to, and renamed to the project's name.
- A parent the database has left invalid with an index attached on every partition (its uncovered partition dropped or detached) is validated in place,
  by attaching one of them again (PostgreSQL 14 to 18 validate it so); one with a partition still uncovered is dropped and created again.
- `init` writes a partition's index with its attach when nothing else would make it: one with a name of its own, every partition index of a parent left
  invalid (written `ON ONLY`), and each index above such one in a chain. A whole parent's clones, with the names PostgreSQL gives them, are left to it,
  unless one has something a clone would not: storage parameters other than the parent's, a comment, or a `CLUSTER` or replica identity mark. Such an
  index is the partition's own and is written with its attach, so a publish of the scaffold keeps its settings (before G-424 they were lost).
- A primary key or unique constraint of a partition attached to the parent's keeps its earlier handling ([`ALTER TABLE`](alter-table.md)).
- On a table that is not partitioned (an inheritance parent too), `ONLY` changes nothing: the index is deployed with it, built as usual, and never reported.
- `publish --concurrently` creates an index `ON ONLY` a partitioned table in the transaction, since PostgreSQL refuses `CONCURRENTLY` for it, and builds a
  declared partition's index on a partition the database has concurrently after the commit, then attaches it ([locks](locks.md)).

## Comments

A comment that names its object, or its object's table, without a schema (`COMMENT ON POLICY po ON t`) is about the first one along the project's `searchPath`, as in
PostgreSQL.

Most comments are compared like any other property. These follow their own rules:

- **A schema's comment** is compared only when the project states one with `COMMENT ON SCHEMA` (`IS NULL` states that it has none): a comment on a
  schema the project does not mention is left alone, `public`'s default comment is not scaffolded or compared, and a schema with a comment is created
  by `publish` if the database lacks it.
- **An extension's comment** follows the schema's rule: it is compared only when the project states one, and the comment an extension comes with is not
  scaffolded ([Extensions](extensions.md)).
- **A constraint's comment** (`COMMENT ON CONSTRAINT name ON table`; not a domain's constraint) is compared only when the project states one; `publish`
  sets, changes, or clears it without dropping the constraint, and a constraint that is dropped and added again for another reason gets its comment back
  (the project's, or the database's when the project states none).
- **A trigger's comment** (`COMMENT ON TRIGGER name ON table`; not an event trigger's) and **a policy's comment** (`COMMENT ON POLICY name ON table`)
  follow the same rule as a constraint's.
- **A key's index:** the index of a primary key, unique, or exclusion constraint has the constraint's name, and `COMMENT ON INDEX t_pkey IS '...'`
  comments it (`LIKE ... INCLUDING COMMENTS` copies such a comment too). The comment is kept on the constraint, not as an index of its own: it is
  deployed with `COMMENT ON INDEX` after the key is added, changed or removed in place without touching the key (`IS NULL` removes it), read back from
  the database so `init` scaffolds it, and compared only when the project states it, as a constraint's comment is. A comment on an ordinary index is
  compared like any other.
- **A column of a view, a materialized view, or a composite type** (`COMMENT ON COLUMN v.a`) is compared like a table column's comment, changed in
  place without rebuilding the view or the type, put back when a view is dropped and created again for a dependency, scaffolded by `init`, and shown by
  `document`.
- **A function's, a procedure's, or an aggregate's comment** goes on the routine PostgreSQL picks, in whichever of the project's files the comment is. With argument types
  (`COMMENT ON FUNCTION app.f(integer)`, or `app.f()` for the one with no arguments) it is the routine with those types, and no other; without them
  (`COMMENT ON FUNCTION app.f`) it is the schema's one routine of that kind and name (without a schema either, the one on the whole `searchPath`): `COMMENT ON FUNCTION` looks among functions and aggregates,
  `COMMENT ON PROCEDURE` among procedures, so a function and a procedure of one name each take their own. As PostgreSQL does, `build` refuses a comment
  whose name is not unique among routines of its kind, or that names only a routine of the other kind; one naming a routine the project does not declare is
  a warning and is ignored. `COMMENT ON AGGREGATE` always writes the argument types (see [aggregates](aggregates.md#comments)). `COMMENT ON ROUTINE`
  looks among all three kinds, so without an argument list its name must be unique among functions, aggregates, and procedures together. Before hkmast 0.5.0 such a
  comment could land on another overload of the same name, one in a file read before its routine's was lost, and an aggregate's was ignored.
- **A comment on something the project does not have** (`COMMENT ON COLUMN public.t.zz` when `t` has no column `zz`, `COMMENT ON TYPE public.nope`), or has as
  another kind (`COMMENT ON TABLE` of a view), is refused by `build`, as PostgreSQL refuses it: an error in the project's `schemas`, a warning outside them
  ([references build cannot resolve](unresolved-references.md)). This holds for a table, a column, an index, a view, a materialized view, a sequence, a type,
  a domain, a constraint, a trigger, a policy, a schema, a collation, a statistics object, and a text search dictionary or configuration. When the project
  declares an extension, a missing type, view, sequence, schema, or other object found by its name alone is a warning, since the extension may have made it.
  A comment on a constraint or a trigger that a partition or a child only takes from its parent, or on a NOT NULL constraint the project does not name, is
  accepted by PostgreSQL but not deployed: a warning says so. A view's missing column is reported only when all its column names are certain, which they are
  not when an item without an alias is a `CASE`, a subquery, or another expression.
  A comment on a column a child table or a partition takes from its parent, when the parent does not have it either, is an error, as is any other statement about a column its table does not have (a `DEFAULT`, a `NOT NULL`, a storage). It is a warning only when the table takes columns from somewhere the project does not declare (a parent, or a view in `LIKE`), where the column may be.

To deploy only the comments of a project, without any other change, use [`publish --comments-only`](comments-only.md).

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
