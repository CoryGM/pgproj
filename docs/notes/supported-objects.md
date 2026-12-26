# What is supported

hkmast reads each kind below from a project's SQL files and from a live database, compares the two, deploys the difference, and writes it
back with `init`. What is deployed is the text you wrote; a normalized form is kept only for comparison ([what is deployed](deployed-as-written.md)). The
order of a publish is dependency-safe ([order](order.md)), and what the project changes under an object in use is dropped and recreated around the change
([dependent objects](dependent-objects.md)). Each kind is checked against real PostgreSQL 14, 15, 16, 17, and 18 servers
([PostgreSQL versions](postgresql-versions.md)).

## Modeled

| Kind | What is covered |
|---|---|
| Schemas | A declared schema is created even with nothing in it; none is ever dropped ([schemas](schemas.md)); its comment and owner; the tables, views, indexes, sequences, triggers, and grants written inside its `CREATE SCHEMA`. |
| Tables and columns | Types with their modifiers, nullability, defaults, identity ([identity columns](identity-columns.md)), stored and, on 18, virtual generated columns ([generated columns](generated-columns.md)), collation, `STORAGE` and `COMPRESSION`, type changes (a widening is not destructive; a move between two enum types, or two range types, goes through text, [enum types](enum-types.md#moving-a-column-to-another-enum-type); one between two composite types is rebuilt by field name, [composite types](composite-types.md#moving-a-column-to-another-composite-type)), and renames declared with `-- @renamed-from` ([renaming columns](../renaming-columns.md)). `UNLOGGED`, storage parameters, `TABLESPACE`, and `USING` ([storage, partitioning, and comments](storage-partitioning-and-comments.md)). |
| Partitioning | `PARTITION BY`, `PARTITION OF` with its bound and element list, a partition written as `CREATE TABLE` plus `ATTACH PARTITION`, a partition's index attached to its partitioned table's index (`ALTER INDEX ... ATTACH PARTITION`), and a partition's own key and exclusion constraint names ([storage, partitioning, and comments](storage-partitioning-and-comments.md), [`ALTER TABLE`](alter-table.md)). |
| Inheritance, typed tables, `LIKE` | `INHERITS` ([table inheritance](inheritance.md)), `CREATE TABLE ... OF type` ([typed tables](typed-tables.md)), and `LIKE ... INCLUDING` ([tables written with `LIKE`](table-like.md)). |
| Constraints | Primary key, unique, foreign key (with `MATCH` and `ON DELETE SET NULL (columns)`), `CHECK`, exclusion (each element with its collation, operator class and ordering, as an index key); a key's `INCLUDE` and index storage parameters; `NULLS NOT DISTINCT`; deferrability; `NOT VALID` ([constraint validity](constraint-validity.md)); PostgreSQL 18's `NOT ENFORCED` and temporal keys; unnamed ones under PostgreSQL's names ([unnamed objects](unnamed-objects.md)). |
| `NOT NULL` | Including PostgreSQL 18's named and `NOT VALID` NOT NULL, `NO INHERIT`, and a child's or partition's own names ([`NOT NULL`](not-null.md)). |
| Indexes | Expressions and predicates (compared as PostgreSQL renders them, [views](views.md)), `INCLUDE`, `NULLS NOT DISTINCT`, operator classes and their options (a class that is the default for the key's type, written out, is the same as none), collation (`pg_catalog."C"` is `"C"`), ordering, storage parameters; an `INVALID` index is reported and rebuilt ([locks](locks.md)). |
| `ALTER TABLE` table settings | `CLUSTER ON` and `SET WITHOUT CLUSTER`, `REPLICA IDENTITY`, the firing mode of triggers and rules (`ENABLE`/`DISABLE [REPLICA|ALWAYS] TRIGGER|RULE`, `TRIGGER USER` and `TRIGGER ALL`, and a trigger's copy on a partition), and row-level security's `ENABLE`/`FORCE` ([`ALTER TABLE`](alter-table.md)). |
| Sequences | Options, `OWNED BY`, `UNLOGGED`; a changed start is recorded, never restarted. Options `CREATE SEQUENCE` refuses (an increment of zero, a type other than `smallint`, `integer`, or `bigint`, bounds outside the type or not in order, a start outside them, a cache below one) are `build` errors in PostgreSQL's words, an identity column's too, and so is `nextval('')`. |
| Views and materialized views | Compared by PostgreSQL's own rendering; options (`security_barrier`, `security_invoker`, check option), column name lists, column comments and defaults, recursive views, views that read each other; a materialized view's indexes, storage parameters, `WITH NO DATA`, `USING`, and `TABLESPACE` ([views](views.md), [query bodies](query-bodies.md)). |
| Functions and procedures | Overload-safe identity, verbatim bodies, SQL-standard bodies ([SQL-standard routine bodies](sql-standard-routine-bodies.md)), `RETURNS TABLE` columns, any language, and their [options](routine-options.md), `SET search_path` included; dependencies from the bodies ([function calls](function-calls.md)). |
| Types | Enums (labels added and renamed in place; a removed or reordered label rebuilds the type under its columns, [enum types](enum-types.md)), composite types (fields added and dropped in place; a retyped field under table columns rebuilds the type under them), range types (with `MULTIRANGE_TYPE_NAME`; a change to one is a drop and create, refused while a column or another type uses it), domains (default, `NOT NULL`, `CHECK`s, collation) ([composite types](composite-types.md)), and base types with their shell and support functions ([base types](base-types.md)). |
| Triggers | `WHEN`, `UPDATE OF`, arguments, constraint triggers, transition tables, firing mode ([triggers](triggers.md)). |
| Row-level security | Policies and a table's `ENABLE`/`FORCE ROW LEVEL SECURITY`; a policy for `current_user`, `current_role` or `session_user` is refused, so name the role ([row-level security](row-level-security.md#roles)). |
| Grants and owners | Grants on schemas, tables, views, sequences, routines, columns, and types and domains ([type privileges](type-privileges.md)), with `REVOKE ... FROM PUBLIC` for PostgreSQL's default on types, domains, routines ([routine privileges](routine-privileges.md)), and the `public` schema ([public schema privileges](public-schema-privileges.md)), `ALL ... IN SCHEMA`, `WITH GRANT OPTION`, [default privileges](default-privileges.md), role memberships ([excluding grants and owners](excluding-grants-and-owners.md)); owners stated with `OWNER TO` ([owners](owners.md)). |
| Comments | On schemas, tables, columns (of tables, views, materialized views, and composite types), constraints, triggers, policies, views, indexes, sequences, types and domains, extensions, routines, collations, statistics, and text search objects ([storage, partitioning, and comments](storage-partitioning-and-comments.md)). |
| Other kinds | [Extensions](extensions.md), [event triggers](event-triggers.md), [casts](casts.md), [operators](operators.md), [aggregates](aggregates.md), [rules](rules.md), [publications](publications.md), [collations](collations.md), [extended statistics](extended-statistics.md), [text search dictionaries and configurations](text-search.md), and [foreign data wrappers, servers, and user mappings](foreign-data.md). |
| Foreign tables | Their server, options, and columns' options, a partition that is one, `CHECK`, triggers, statistics, grants, owner, and comments; a move to another server drops and creates the table ([foreign data](foreign-data.md#foreign-tables)). |
| Schema-per-tenant databases | A template applied to each tenant's schema ([tenants](tenants.md)). |

## Not modeled

These are reported by `build` when a project states them, and not read from a database by `diff`, `publish`, or `init`
([statements that are not modeled](unmodeled-statements.md)):

- roles and their settings, tablespaces, databases and database-level settings, and subscriptions (cluster-wide: a grant, membership, or owner naming a
  role and a table's `TABLESPACE` are modeled, and `publish` checks they exist; [roles](roles.md), [tablespaces](tablespaces.md));
- operator classes and families, access methods, transforms, languages, conversions, text search parsers and templates, and security labels;
- a column's statistics target (`SET STATISTICS`) and options (`SET (n_distinct = ...)`): `diff` does not report them, and `publish` leaves them alone except on a column it
  drops and adds again; set them in a post-deploy script;
- a shell type the project never defines ([base types](base-types.md));
- comments on event triggers, rules, operators, aggregates, casts, publications, and a domain's constraints;
- the `ALTER` forms the [statements page](unmodeled-statements.md) lists: a project states each object's final form in its `CREATE`.

An index of a plain table that PostgreSQL marks `INVALID` is reported by `diff` and rebuilt by `publish`, but `init` leaves it out, as `pg_dump` does. An index `ON ONLY` a partitioned table, which is `INVALID` until its partitions' indexes are attached, is deployed `ON ONLY` as written, not reported for being invalid, and kept by `init`, which writes it `ON ONLY` with the partitions' indexes attached to it ([partitioning](storage-partitioning-and-comments.md#partitioning)).

Each kind's limits are on its page in the [notes](README.md), and the [changelog](../../CHANGELOG.md) lists what each release adds.

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
