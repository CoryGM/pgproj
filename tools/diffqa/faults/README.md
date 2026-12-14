# Publishing to a busy database, and one that fails partway

This runs `hkmast publish --execute --concurrently --lock-timeout 2s` where it is hardest: on a database being written to, and on one whose connection or server goes
away partway. The other harnesses here compare schemas ([`../README.md`](../README.md)); this one checks the publish itself.

`v1` is a small project and `v2` the same one changed, with one of each kind of work a publish does in its transaction and after it: columns, an enum label, a view, a
function, a new table, a new index, a changed one, a partitioned table's, a `CHECK`, a foreign key, a unique constraint, a primary key. Nothing in `v2` loses data, so no
publish of it may ask for `--allow-destructive`. `psql` runs `v2` into an empty database, and that database's dump is what every publish must end at.

## Run it

You need Docker, the .NET SDK, and Git Bash or another POSIX shell. No server publishes a host port, and the containers and their volumes are removed at the end.

```sh
tools/diffqa/faults/run.sh             # both parts, on PostgreSQL 18: about 15 minutes
tools/diffqa/faults/run.sh load        # only the busy database: about 3 minutes
tools/diffqa/faults/run.sh faults      # only the failures
PG_IMAGE=postgres:14 tools/diffqa/faults/run.sh
ONLY='cut 137' NO_BUILD=1 tools/diffqa/faults/run.sh faults   # one failure, with the build made before
```

It exits 1 when a check fails. `tools/diffqa/work/faults/out` (not tracked) holds `steps.txt`, the numbered statements of a publish, and `messages.txt`, what `publish`
said for each failure.

## `faults`: a failure at every statement

hkmast connects through `proxy.py`, which counts the statements it sends. The first publish has no fault and gives the list; then, for every statement from the
transaction's `BEGIN` to the end, the database is made again from `v1` and the publish fails there, in each of these ways:

| Fault | What happens |
|---|---|
| `cut` | the connection is lost before the statement is sent |
| `lose` | the connection is lost after it is sent: the server runs it, and hkmast never hears how it went |
| `terminate` | an administrator ends the session (`pg_terminate_backend`) |
| `crash` | a server process is killed, so the server ends every session and recovers from its log |
| `interrupt` | for a concurrent index build or drop: the session is ended in the middle of it, which leaves an `INVALID` index |

After each one:

- up to the commit, the database is exactly `v1` again; after it, the transaction's work is there;
- `publish` exits 1 and says what was applied;
- the same publish run again succeeds without any other option, `diff --exit-code` then finds nothing, the dump is the reference's, and no index is `INVALID`. After the
  commit, a rerun without `--concurrently` is checked too;
- the rerun builds no finished index again, and scans no table inside its transaction;
- no row has changed.

## `load`: a database being written to

`pgbench` inserts into and updates every table that changes, from eight sessions, on two million orders, while the publish runs:

- with `--concurrently`, and without it for comparison;
- while another transaction holds one of the tables: the publish must give up at the lock timeout, with nothing applied;
- while another session holds an old snapshot, as a backup does: a concurrent build must give up at the timeout and drop what it was building.

Each prints the writers' slowest transaction and the longest time one waited behind the publish, which must stay within the lock timeout (and a second for the statement
itself) when `--concurrently` is given. Every transaction `pgbench` was told is committed must be there, and the writers may meet no error. `pgbench` retries its own
deadlocks; when the server ends the publish instead, it must say that nothing was applied, and it is run again.

## Known gaps

`KNOWN` in `faults.py` names the open gaps these checks meet. They are counted and shown at the end, and do not fail the run. When one is fixed, the run fails until it is
taken out of the list, and from then on its check guards the fix.
