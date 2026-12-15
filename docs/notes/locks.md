# Locks and large tables

`publish --execute` runs its script in one transaction. Most of what it does takes a moment, but some changes to a table that already exists hold a heavy lock for as long as they take, which on a large table can be minutes, while the application waits.

## The warning

Before anything runs, in `--dry-run` and `--output` and before `--execute`, `publish` names each such change. Nothing is refused for it:

```
Warning: these changes rewrite, scan, or block writes to a table that already exists, for as long as they take on a large table:
  public.orders: ALTER COLUMN total TYPE rewrites the table and its indexes under an ACCESS EXCLUSIVE lock
  public.orders: CREATE INDEX orders_customer blocks writes to the table while the index is built
```

What is named:

- **Rewrites the table and its indexes** (`ACCESS EXCLUSIVE`, nothing else can read or write the table): a column type change, except a binary-coercible widening (`varchar(10)` to `varchar(20)` or to `varchar` or `text`, a `varbit` made longer, a `numeric` given more precision with the same scale); `SET ACCESS METHOD`; `SET LOGGED` or `SET UNLOGGED`; and an added column that is an identity, a serial, a stored generated column, or has a default that calls a volatile function (`random()`, `clock_timestamp()`, `gen_random_uuid()`, `nextval()`, or a project function not declared `IMMUTABLE` or `STABLE`). An added column with a constant or a `now()` default does not rewrite the table.
- **Scans the whole table under its lock:** `SET NOT NULL`; an added `CHECK` (`ACCESS EXCLUSIVE`); an added foreign key (`SHARE ROW EXCLUSIVE` on the table and the one it references). A constraint written `NOT VALID` does not scan; `VALIDATE CONSTRAINT` does it later under a lighter lock.
- **Blocks writes while an index is built:** a new index (`SHARE`), and a new primary key, unique, or exclusion constraint (which build one). Not an index `ON ONLY` a partitioned table, which is made on the parent alone and builds nothing. A partition's index the project declares and attaches is built on its partition like any index; the attach itself (`ALTER INDEX ... ATTACH PARTITION`) takes a `SHARE UPDATE EXCLUSIVE` lock on the parent index and an `ACCESS EXCLUSIVE` lock on the partition's index only for a moment, and is not named, nor is renaming the index PostgreSQL makes on a new partition.
- **Rebuilds the column's indexes** (`ACCESS EXCLUSIVE`): a column given another collation that keeps its type, or widens it as above. The rows are not rewritten.

A table the same script creates has no rows yet, so nothing on it is named.

## `--lock-timeout`

Before a statement can change a table, it waits for its lock. If another session is in the middle of a long transaction on that table, the publish waits behind it, and every query on the table that comes after waits behind the publish: the application stalls until the long transaction ends.

`publish --execute --lock-timeout 5s` waits at most that long for each lock. Past it, the statement fails, the whole script is rolled back (nothing is applied), and the error names the statement that was waiting:

```
Publish failed: a lock was not granted within --lock-timeout 5s, so nothing was applied (the script was rolled back). The statement waiting for it: ALTER TABLE "public"."orders" ALTER COLUMN ...
```

Run it again later. The value is any duration PostgreSQL's `lock_timeout` takes: `500ms`, `5s`, `2min`, or a number of milliseconds. It is off unless given. With `--dry-run` or `--output`, the script starts with `SET lock_timeout = '5s';`, so it waits the same way when someone else runs it.

The timeout bounds the wait for a lock, not how long a statement runs once it has the lock: a rewrite named above still takes as long as it takes. For indexes and constraints, `--concurrently` (below) avoids the long lock.

How long a statement may run is not limited, unless the connection string gives a limit: `Command Timeout=600` stops a statement after 600 seconds, and the error says so. Before 0.6.0 every statement stopped after 30 seconds, the default of the driver pgproj connects with. TCP keepalives are on unless the connection string turns them off (`Tcp Keepalive=false`), as `psql` has them, so a connection whose network goes silent is found dead by the operating system (after about two hours with its default settings) rather than waited on for ever.

### Locks `diff` takes

`diff` changes nothing, but to compare what PostgreSQL rewrites when it stores it, `diff` and `publish` create the project's version of each object on the
target, in a transaction that is always rolled back, and read the server's rendering back. Most of it is made on temporary copies, which only read-lock the
tables they copy (`ACCESS SHARE`, kept until that kind of object is done: it lets every query through, but an `ALTER TABLE` waits for it). Some kinds lock
the live object against every other query (`ACCESS EXCLUSIVE`):

- **A trigger's `WHEN`, a rule, or a policy:** it is dropped and created again on its table. Each one is rendered in a transaction of its own, so its table
  is locked only for that moment.
- **Views, when the project renames a column** (`@renamed-from`): while the views are rendered, every column the project renames is renamed on its live
  table (and a view's columns on the live view, when its rendering shows them renamed), so those tables and views stay locked until the views are done,
  whether or not a view uses the column.

A publication's row filter is rendered on a copy too, though not a temporary one, since a publication cannot hold a temporary table: an ordinary table
`LIKE` the live one in the same schema, put in a scratch publication, both rolled back with the rest. It locks the live table as any copy does
(`ACCESS SHARE`), and nothing else sees it.

Each rendering waits at most `--lock-timeout` for a lock (`diff --lock-timeout`, and `publish`'s, which also bounds its script), or 2 seconds when it is not
given. An object whose lock is not granted in time is compared without the server's rendering, and the run warns which ones (`renderingLockWaits` in
`diff --format json`): they can read as changed when they are not, and `publish` may drop and create them again for nothing. Once one rendering has waited
out the timeout on a table (a trigger, rule, or policy on it, a renamed column of it, or a temporary copy of it), nothing else on that table is waited for
in the same run, and a view that waited it out is not tried again.

### Reading the database

Before it renders anything, `diff` reads the database's catalog, and so do `publish`, `init`, `document`, and a run with `--source-connection` (which
reads the source). The catalog itself takes no lock on what it describes, but the server functions that print a definition do: a column's default
or a check (`pg_get_expr`), an index (`pg_get_indexdef`), a view (`pg_get_viewdef`), a constraint, trigger, rule, policy, partition key or bound,
extended statistics, and a function with a SQL-standard body (`BEGIN ATOMIC`, `RETURN`) each take `ACCESS SHARE` on their table for the moment they
are read. That lets every query through, but it waits while another session holds the table `ACCESS EXCLUSIVE` (a `LOCK TABLE`, an `ALTER TABLE`
in a long transaction), or queues behind one waiting for it.

The read waits for such a lock as long as a rendering does: `--lock-timeout` for `diff` and `publish`, 2 seconds when it is not given and for `init`
and `document`, which have no such option. Past it, the run stops before anything is compared, written, or changed, and the error names the table:

```
Diff failed: the database could not be read, because another session holds a lock on public.orders (ACCESS EXCLUSIVE) that was not released within 2s. Run it again once the lock is released, or with a longer --lock-timeout.
```

The exit code is `1`. `diff --format json` and `build --format json` write their document with the status `locked` and that message, and a program
that calls the library gets the status `Locked` ([Using pgproj as a library](../library.md)).

Unlike a rendering, a definition that cannot be read is not left out with a warning: the table would be missing from what was read, and `publish`
would try to create it again. Each statement of the read runs on its own, so the read holds no lock between statements, and none is left held or
waited for once it stops.

With `--source-connection`, the source is read as one consistent state all the same, without holding its locks for the whole read: one connection
exports a snapshot (`pg_export_snapshot()`) in a read-only transaction that takes no lock on any table, and a second connection, opened with the same
connection string, reads each kind of object (the tables, the constraints, the views, the triggers, ...) in a short read-only transaction that imports
it. A lock the read takes lasts as long as reading that kind of object, well under a second on a database of 2,000 tables, not the whole read, so an
`ALTER TABLE` on the source waits for one step at most. A change committed on the source during the read is not seen: the read describes the source as it
was when it began. Each short transaction waits at most the lock timeout, as above.

### A source that changes while it is read

The snapshot does not reach everything. The functions that print a definition (`pg_get_viewdef`, `pg_get_triggerdef`, `pg_get_ruledef`,
`pg_get_indexdef`, ...) read the catalog as it is now, not as the snapshot sees it, so a view, trigger, rule, or table dropped or altered on the source in the
middle of the read could leave a mix of two states, or fail the read with the server's error (`could not open relation with OID ...`, `cache lookup failed ...`).
`pg_dump` has the same limit and does not notice it. pgproj does: as the snapshot is exported it takes a fingerprint of the catalogs the read describes
(`pg_namespace`, `pg_class`, `pg_attribute`, `pg_attrdef`, `pg_constraint`, `pg_index`, `pg_inherits`, `pg_partitioned_table`, `pg_sequence`, `pg_trigger`,
`pg_rewrite`, `pg_policy`, `pg_proc`, `pg_type`, `pg_enum`, `pg_range`, `pg_statistic_ext`, `pg_publication` with its tables and schemas, `pg_collation`,
`pg_operator`, `pg_cast`, `pg_aggregate`, `pg_event_trigger`, `pg_default_acl`, `pg_ts_config`, `pg_ts_dict`, the foreign-data catalogs, `pg_extension` and
what belongs to an extension: for each, how many rows it has and the sum of the `xmin` of its rows, which any committed change moves), and takes it again
with a statement of its own when the read is over. If they differ, the run stops, before anything is compared, written, or changed:

```
Diff failed: the source database changed while it was read, so what was read could mix two states of it. Run it again.
```

A read that failed with a server error while the fingerprints differ is reported with the same message (the server's error is kept inside it), and one
that failed with the catalogs unchanged is reported as it is. The status is `ConnectionFailed` (`connectionFailed` in the JSON: the source could not be
read) for `build`, `diff`, and `publish`, in the command line and in the library, and the exit code is `1`; there is no status of its own. The check costs
two statements of about 20 ms each on a database of 2,000 tables and 10,000 relations, against a read of about 4 seconds.

What it does not do:

- **It is conservative.** Any committed change to those catalogs counts, also one the snapshot would have read consistently and one that changes no
  definition: a `GRANT` or `REVOKE` (they rewrite the object's row), and `TRUNCATE`, `VACUUM FULL`, `CLUSTER`, and `REINDEX` (they give a table or index a new
  file). Run it again; on a source that is being migrated, wait for the migration. `ANALYZE`, `VACUUM` (`FREEZE` too), autovacuum, and the temporary tables
  other sessions make and drop change none of it.
- **It cannot see what it does not fingerprint:** comments, dependencies other than an extension's members, statistics, a sequence's value, and cluster-wide
  objects (roles, tablespaces), none of which the read prints with a function that reads the catalog as it is now.
- **It compares two moments, not the way between them:** an object dropped and made again is a change (a new row), but a change made and undone inside one
  transaction, or never committed, is not.

## `--concurrently`

`publish --execute --concurrently` takes the slow part of new indexes and constraints on tables that already exist out of the transaction. The transaction runs first and commits; then each of these statements runs on its own, one at a time:

- **A new index:** `CREATE INDEX CONCURRENTLY`, which lets the table be written while the index is built (`SHARE UPDATE EXCLUSIVE`). On a partitioned table, where PostgreSQL refuses that, the index is created `ON ONLY` the parent in the transaction, then built concurrently on each partition and attached to the parent's, one partition at a time. A partition the same publish creates is empty; its index is made in the transaction. An index the project itself writes `ON ONLY` a partitioned table builds nothing (and PostgreSQL refuses `CONCURRENTLY` for it), so it is created in the transaction as written, and no partition gets an index from it. A partition's index the project declares and attaches (G-414) is built concurrently on a partition the database has, under its own name, and then attached; the parent's partition steps build no second index there. A sub-partitioned table's indexes stay in the transaction.
- **A changed index:** the new definition is built concurrently under a temporary name (`<name>_pgproj_new`), the old index dropped with `DROP INDEX CONCURRENTLY`, and the new one renamed. Not when a column the index uses is dropped or changes type in the same publish, and not for the index the table's replica identity uses: those are rebuilt in the transaction. A partition's index attached to nothing that a whole index created in the same publish would take over (G-422) is dropped in the transaction, before that index, and built again concurrently after the commit: it is missing for that moment, and the drop takes its table's lock.
- **A new foreign key or `CHECK`:** added `NOT VALID` in the transaction, which does not scan the table, then `VALIDATE CONSTRAINT` after it, which scans under a lock that lets the table be read and written. A foreign key on a partitioned table stays in the transaction before PostgreSQL 18, which is the first to accept `NOT VALID` for one. One the database already has `NOT VALID` and the project wants valid, such as after a publish that stopped before validating it, is validated after the transaction too. A column's `NOT NULL` is not: setting or validating one stays in the transaction.
- **A new unique constraint, or a primary key whose columns are already `NOT NULL`:** `CREATE UNIQUE INDEX CONCURRENTLY`, then `ADD CONSTRAINT ... USING INDEX`, which takes a brief lock. A primary key on a column that allows nulls stays in the transaction: `USING INDEX` would make the column `NOT NULL`, scanning the table under `ACCESS EXCLUSIVE`.
- Each index's comment, `CLUSTER ON`, and `REPLICA IDENTITY USING INDEX` follow it.

These stay in the transaction: everything on a table the same publish creates (it has no rows), an exclusion constraint (it has no `USING INDEX` form), a changed key or exclusion constraint (its index cannot be dropped concurrently), a key a new foreign key in the same publish references (it must exist first), a unique index that an existing foreign key may rely on when it changes, an index on a table with a sub-partitioned partition, and an expression index on a partitioned table written in a way pgproj cannot name per partition.

`--lock-timeout` applies to each of the statements after the commit too. The warning above names only what is left in the transaction, and the lock-table estimate counts only the transaction.

**When a statement after the commit fails** (a duplicate key in a new unique index, a row a new constraint rejects, a lock not granted in time), what was committed stays. `publish` drops the index that statement was building, so no half-built index is left behind, and exits with `1`:

```
Publish failed: step 1 of 2 after the commit failed (build the index of unique constraint t_email_key on public.t concurrently): 23505: could not create unique index "t_email_key"
  The statement that failed: CREATE UNIQUE INDEX CONCURRENTLY "t_email_key" ON "public"."t" ("email");
  Dropped what it was building: DROP INDEX CONCURRENTLY IF EXISTS "public"."t_email_key";
  The transaction and the steps before this one were committed. Not done:
    build the index of unique constraint t_email_key on public.t concurrently
    add unique constraint t_email_key using its index
  Run pgproj publish --execute --concurrently again to do the rest.
```

Fix the cause and run it again: the next `publish --concurrently` compares the database as it now is and does what is left.

An index that was finished is used, not built again, when it is what the project states:

- a changed index under its temporary name is swapped in;
- the index of a key not added yet is taken by its constraint;
- a partitioned table's index gets only what it lacks: a partition's finished index is attached, and the missing ones are built. Not for a unique index on a table a foreign
  key references, and not when a partition is itself partitioned or is a foreign table: that index is dropped and built again.

An index that is not what the project states (the project changed since, or the index is `INVALID` or has a comment) is dropped and built again. When the statement that puts a
finished index in place (the old one's `DROP INDEX`, or `ADD CONSTRAINT`) fails because a lock was not granted in time, because of a deadlock, or because it was canceled,
`publish` keeps the index and says so: `Kept the finished index`. A publish without `--concurrently` uses none of these: it drops them and builds in its transaction.

**When the connection is lost** (the network, a server restart, a session an administrator ended), `publish` says what it knows. During the transaction, nothing was applied.
During the `COMMIT` itself the server's answer never came, so the transaction may have been committed, whole, or rolled back. After the commit, the message names the step that
was running and what is left; that step may have finished, or have left an `INVALID` index. In each case, run the same publish again, or `pgproj diff` first to see what is left.

**A printed or written script** (`--dry-run`, `--output`) has the transaction between `BEGIN;` and `COMMIT;`, then the statements for after the commit
below this line:

```
-- pgproj --concurrently: the statements below run outside a transaction, one at a time
```

Run it with `psql -v ON_ERROR_STOP=1 -f deploy.sql`: psql then stops at the first error, so the statements below the line are not run after a
transaction that failed and was rolled back. `publish` warns so. Do not add `--single-transaction`, which would make `CREATE INDEX CONCURRENTLY` fail.
With `--lock-timeout`, the script starts with `SET lock_timeout`, before the `BEGIN`, so it bounds both parts.

### An `INVALID` index

A `CREATE INDEX CONCURRENTLY` that fails, whoever ran it, can leave an index PostgreSQL marks `INVALID`: queries do not use it, but its name is taken. `pgproj` reads that state:

- `diff` reports it (`Valid: 'False' -> 'True'`), so it is never taken for finished.
- `publish` rebuilds it: concurrently with `--concurrently`, in the transaction without it (with the warning above).
- `init` leaves it out, as `pg_dump` does for an index of a plain table, and warns with its name; add it to the project if you want it.

An index on a partitioned table is different: one created `ON ONLY` the parent is `INVALID` until every partition's index is attached, which is normal and not a failed build. `pgproj` reads it as an index built `ON ONLY`, not as an unfinished one: `init` keeps it and writes it `ON ONLY`, and a project that states `CREATE INDEX ... ON ONLY p (a)` is deployed so and left alone, invalid, until an index of each partition is attached, which the project can state with `ALTER INDEX ... ATTACH PARTITION` (G-414). A project that states the index without `ONLY` gets it rebuilt on every partition, or, with `--concurrently`, only the partitions' indexes it lacks ([partitioning](storage-partitioning-and-comments.md#partitioning)).

## The lock table and `--allow-lock-limit`

Every relation the script creates, alters, or drops stays locked until the transaction commits, and PostgreSQL keeps those locks in one table shared by every
session, of `max_locks_per_transaction * (max_connections + max_prepared_transactions)` locks: 6,400 with the defaults. A script that needs more fails partway
with `out of shared memory` and is rolled back. A schema of thousands of tables or partitions, or a schema per customer, reaches it.

Before anything runs, `publish` estimates the locks the script holds, on the generous side: one for each table and partition, index, sequence, view, and
materialized view it creates, alters, or drops, two more for a new table's TOAST table and index, a copy of an index on each partition of a partitioned table, and
the existing table a new foreign key references. Then:

- **Over the limit,** `--execute` refuses the script before anything runs, unless `--allow-lock-limit` is given:

  ```
  Publish failed: the script holds about 7,200 locks until it commits, more than the server's lock table holds (max_locks_per_transaction 64 * (max_connections 100 + max_prepared_transactions 0) = 6,400), so it would fail partway with "out of shared memory" and roll back. Raise max_locks_per_transaction to at least 90 (it takes a server restart), or publish in smaller steps.
  ```

- **From 80% of it,** `publish` warns, since other sessions use the same table.
- `--dry-run` and `--output` only warn: the script may be meant for another server.

Raising `max_locks_per_transaction` is the usual fix (it takes a restart). `--allow-lock-limit` is for when you know the estimate is too generous for your server.

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
