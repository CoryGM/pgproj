"""The checks of G-420, run inside the harness container by run.sh. See README.md."""
import os
import re
import subprocess
import sys
import tempfile
import threading
import time

import psycopg2

from proxy import DROP, LOSE, SEND, Proxy

HERE, WORK, HOST = os.path.dirname(os.path.abspath(__file__)), "/work", os.environ["PGHOST"]
HKMAST, OUT = f"{WORK}/hkmast/hkmast", f"{WORK}/out"
LOCK_TIMEOUT = 2.0
TABLES = "app.customer, app.orders, app.tag, app.event"
SMALL, LARGE = 2_000, 2_000_000
SECONDS = 25  # how long the writers write
# Open gaps these checks meet: counted and shown, not failures. A gap that is fixed is taken out, and its check then fails if it comes back.
KNOWN = {"G-451", "G-452", "G-453"}
failures = 0
met = {}
proxy = Proxy((HOST, 5432))


def check(ok, what, why=""):
    global failures
    if not ok:
        failures += 1
        print(f"FAIL  {what}: {why}")
    return ok


def known(gap, ok, what, why):
    """A check an open gap is expected to fail."""
    if gap not in KNOWN:
        return check(ok, what, why)
    if not ok:
        met.setdefault(gap, []).append(f"{what}: {why}")
    return ok


def connect(db="postgres"):
    for _ in range(300):
        try:
            connection = psycopg2.connect(host=HOST, dbname=db, application_name="harness", connect_timeout=5)
            connection.autocommit = True
            return connection
        except psycopg2.OperationalError:
            time.sleep(0.1)
    raise SystemExit("the server does not answer")


def query(sql, db="postgres"):
    connection = connect(db)
    try:
        with connection.cursor() as cursor:
            cursor.execute(sql)
            return cursor.fetchall() if cursor.description else None
    finally:
        connection.close()


def psql(db, *args):
    done = subprocess.run(["psql", "-X", "-q", "-v", "ON_ERROR_STOP=1", "-d", db, *args], capture_output=True, text=True)
    if done.returncode:
        raise SystemExit(f"psql failed on {db}: {done.stderr}")


def fresh(db, template):
    query(f"DROP DATABASE IF EXISTS {db} WITH (FORCE)")
    query(f"CREATE DATABASE {db} TEMPLATE {template}")


def seed(db, orders):
    """A v1 database with rows every constraint of v2 accepts."""
    query(f"CREATE DATABASE {db}")
    psql(db, "-f", f"{HERE}/v1/sql/schema.sql")
    query(f"INSERT INTO app.customer (email, name) SELECT 'c' || i || '@example.com', 'c' || i FROM generate_series(1, 1000) i", db)
    query(f"INSERT INTO app.orders (customer_id, status, amount) SELECT 1 + i % 1000, (ARRAY['new', 'paid', 'sent'])[1 + i % 3]::app.order_status, i % 500 FROM generate_series(1, {orders}) i", db)
    query("INSERT INTO app.tag SELECT 't' || i, 'tag ' || i FROM generate_series(1, 500) i", db)
    query(f"INSERT INTO app.event SELECT i, date '2026-01-01' + (i % 700)::int, 'k' || i % 20 FROM generate_series(1, {orders}) i", db)
    query("VACUUM ANALYZE", db)


def dump(db):
    text = subprocess.run(["pg_dump", "-s", db], capture_output=True, text=True, check=True).stdout
    # A server since November 2026 (18.7, 17.12, 16.16, 15.20, 14.25) keeps a version of each column in its options, which an older pg_dump prints.
    text = re.sub(r"^ALTER TABLE .* SET \(pg_attver=\d+\);$", "", text, flags=re.M)
    # The project does not name the partitions' indexes, so the number PostgreSQL's rule adds to a name that is taken (_idx1) is no difference.
    return sorted(re.sub(r"\b(event_\d+_kind_idx)\d+\b", r"\1", line) for line in text.splitlines() if line.strip() and not line.startswith(("--", "\\")))


def difference(expected, actual):
    """The first lines two dumps differ in."""
    import difflib
    return "\n      ".join([l for l in difflib.unified_diff(expected, actual, "expected", "actual", lineterm="", n=0) if not l.startswith("@@")][:14])


def rows(db):
    """Every value v1 has; the order trigger's timestamp is not one a publish may touch either."""
    return query("SELECT (SELECT md5(string_agg((id, email, name)::text, ',' ORDER BY id)) FROM app.customer), (SELECT md5(string_agg((id, customer_id, status, amount, updated_at)::text, ',' ORDER BY id)) FROM app.orders), "
                 "(SELECT md5(string_agg((code, label)::text, ',' ORDER BY code)) FROM app.tag), (SELECT md5(string_agg((id, at, kind)::text, ',' ORDER BY id, at)) FROM app.event)", db)[0]


def hkmast(command, db, *options, port=5432, host=HOST, timeout=180):
    target = f"Host={host};Port={port};Username=postgres;Password=qa;Database={db};Timeout=30;Command Timeout=0;Pooling=false"
    try:
        done = subprocess.run([HKMAST, command, "--project", f"{HERE}/v2/hkmast.json", "--target-connection", target, *options], capture_output=True, text=True, timeout=timeout)
        return done.returncode, done.stdout + done.stderr
    except subprocess.TimeoutExpired as late:
        return "timeout", ((late.stdout or b"") + (late.stderr or b"")).decode()


def publish(db, *options, **where):
    return hkmast("publish", db, "--execute", "--lock-timeout", f"{LOCK_TIMEOUT:g}s", *options, **where)


def failure(output):
    """What publish said from its failure on, or the last lines when it said none."""
    at = output.find("Publish failed")
    return output[at:].strip() if at >= 0 else "(no 'Publish failed') " + " / ".join(output.strip().splitlines()[-4:])


def settled(db):
    """Waits until no session but the harness's own is left in the database."""
    for _ in range(600):
        if not query(f"SELECT 1 FROM pg_stat_activity WHERE datname = '{db}' AND pid <> pg_backend_pid() AND backend_type = 'client backend'"):
            return True
        time.sleep(0.1)
    return False


def converges(db, name, reference, *options):
    """A publish to what the fault left does the rest, says nothing is left, and the database is the one psql makes."""
    built = finished(db)
    proxy.arm()
    code, output = publish(db, *options, host="127.0.0.1", port=proxy.port)
    for _ in range(4):
        if code == 0 or "40P01" not in output:
            break
        code, output = publish(db, *options)  # the writers won a deadlock
    if not check(code == 0, f"{name}: rerun", f"exit {code}: {failure(output)}"):
        return False
    if options:
        again = sorted(set(built) - set(finished(db)))
        known("G-452", not again, f"{name}: the rerun keeps the indexes that were finished", ", ".join(built[oid] for oid in again))
        validated = [" ".join(sql.split()) for sql in transaction(proxy.steps) if "VALIDATE CONSTRAINT" in sql]
        known("G-453", not validated, f"{name}: the rerun scans no table in its transaction", "; ".join(validated))
    code, output = hkmast("diff", db, "--exit-code")
    ok = check(code == 0, f"{name}: diff after the rerun", f"exit {code}: " + "\n      ".join(output.strip().splitlines()[-25:]))
    actual = dump(db)
    ok &= check(actual == reference, f"{name}: the database after the rerun", difference(reference, actual))
    invalid = query("SELECT indexrelid::regclass::text FROM pg_index WHERE NOT indisvalid", db)
    return ok & check(not invalid, f"{name}: invalid indexes after the rerun", invalid)


def finished(db):
    """The valid indexes by OID, without the ones v1 has in another shape."""
    return {oid: name for oid, name in query("SELECT indexrelid, indexrelid::regclass::text FROM pg_index WHERE indisvalid AND indexrelid >= 16384 "
                                             "AND pg_get_indexdef(indexrelid) !~ 'orders_status_idx .*\\(status\\)$'", db)}


def bounds(steps):
    """Where the transaction of a publish begins and commits, counted from 1: the last one, after those its comparison rolls back."""
    commit = max(i for i, sql in enumerate(steps, 1) if sql.strip().rstrip(";").upper() == "COMMIT")
    return max(i for i, sql in enumerate(steps[:commit], 1) if sql.strip().upper().startswith("BEGIN")), commit


def transaction(steps):
    if not any(sql.strip().rstrip(";").upper() == "COMMIT" for sql in steps):
        return []  # nothing to do
    begin, commit = bounds(steps)
    return steps[begin - 1:commit]


# --- failures at every statement -----------------------------------------------------------------------------------------------------------------

def gone(pid):
    while query(f"SELECT 1 FROM pg_stat_activity WHERE pid = {pid}"):
        time.sleep(0.02)


def cut(connection, sql):
    """The network goes away before the statement is sent."""
    return DROP


def lose(connection, sql):
    """The network goes away after the statement is sent: the server runs it, and hkmast never hears how it went."""
    return LOSE


def terminate(connection, sql):
    """An administrator ends the session between two statements."""
    query(f"SELECT pg_terminate_backend({connection.pid})")
    gone(connection.pid)
    return SEND


def crash(connection, sql):
    """A server process dies: the server ends every session and recovers from its log, as after a power cut."""
    try:
        query(f"COPY (SELECT 1) TO PROGRAM 'kill -9 {connection.pid}'")
    except psycopg2.Error:
        pass
    time.sleep(0.3)
    query("SELECT 1")
    return SEND


def interrupt(connection, sql):
    """The session is ended in the middle of a concurrent build or drop, held there by a transaction that has written to every table."""
    writer = connect(query(f"SELECT datname FROM pg_stat_activity WHERE pid = {connection.pid}")[0][0])
    writer.cursor().execute(f"BEGIN; LOCK TABLE {TABLES} IN ROW EXCLUSIVE MODE")

    def later():
        for _ in range(500):
            if query(f"SELECT 1 FROM pg_stat_activity WHERE pid = {connection.pid} AND wait_event_type = 'Lock'"):
                break
            time.sleep(0.02)
        else:
            check(False, "interrupt", f"the server never waited in: {sql}")
        query(f"SELECT pg_terminate_backend({connection.pid})")
        gone(connection.pid)
        writer.close()

    threading.Thread(target=later, daemon=True).start()
    return SEND


def faults():
    before, after = dump("small"), dump("reference")
    fresh("traced", "small")
    proxy.arm()
    code, output = publish("traced", "--concurrently", host="127.0.0.1", port=proxy.port)
    if not check(code == 0, "publish with no fault", f"exit {code}: {failure(output)}"):
        return
    steps = list(proxy.steps)
    begin, commit = bounds(steps)
    with open(f"{OUT}/steps.txt", "w") as file:
        file.writelines(f"{i:4} {'transaction' if i < commit else 'COMMIT' if i == commit else 'after'}  {' '.join(sql.split())}\n" for i, sql in enumerate(steps, 1) if i >= begin)
    check(dump("traced") == after, "publish with no fault: the database", difference(after, dump("traced")))
    print(f"a publish is {len(steps)} statements: {begin - 1} read and compare, {commit - begin + 1} are the transaction, {len(steps) - commit} run after it")
    intact = rows("small")
    only = os.environ.get("ONLY", "").split()
    messages = {}
    count = 0
    for at in range(begin, len(steps) + 1):
        sql = steps[at - 1]
        for fault in (cut, lose, terminate, crash, interrupt):
            if fault is interrupt and not (at > commit and "INDEX CONCURRENTLY" in sql):
                continue
            if only and only != [fault.__name__, str(at)]:
                continue
            name = f"{fault.__name__} {at} ({' '.join(sql.split())[:70]})"
            count += 1
            fresh("broken", "small")
            proxy.arm(at, fault)
            code, output = publish("broken", "--concurrently", host="127.0.0.1", port=proxy.port)
            fired = proxy.fired
            proxy.arm()
            if not check(fired == sql, f"{name}: the fault", f"it met {fired!r}"):
                continue
            check(settled("broken"), f"{name}: the session", "still there after a minute")
            said = failure(output)
            messages.setdefault((fault.__name__, "transaction" if at < commit else "COMMIT" if at == commit else "after"), {}).setdefault(re.sub(r"\s+", " ", said)[:700], []).append(at)
            if at == len(steps):  # only the session's lock timeout is left to reset: everything is applied
                known("G-451", code == 0, f"{name}: what publish says when all is done", f"exit {code}: {said}")
            else:
                check(code == 1 and said.startswith("Publish failed"), f"{name}: what publish says", f"exit {code}: {said}")
                wanted = "Nothing was applied" if at < commit else "may have been committed" if at == commit else "Not done:"
                known("G-451", wanted in said, f"{name}: what publish says", f"no '{wanted}' in: {said}")
            state = dump("broken")
            if at < commit or (at == commit and fault is not lose):
                check(state == before, f"{name}: nothing is applied", difference(before, state))
            else:
                check(state != before, f"{name}: the transaction stays", "the database is as it was before the publish")
                check("rolled back" not in said and "othing was applied" not in said, f"{name}: what publish says of the commit", said)
            if at >= commit:
                fresh("plain", "broken")
                converges("plain", f"{name}, rerun without --concurrently", after)
            converges("broken", name, after, "--concurrently")
            check(rows("broken") == intact, f"{name}: the rows", "they changed")
    with open(f"{OUT}/messages.txt", "w") as file:
        for (fault, part), said in messages.items():
            for text, where in said.items():
                file.write(f"{fault}, {part}, at {where}\n    {text}\n")
    print(f"{count} faults; what publish said for each kind: work/faults/out/messages.txt")


# --- a busy database ----------------------------------------------------------------------------------------------------------------------------

WRITES = r"""\set customer random(1, 1000)
\set order random(1, {orders})
\set n random(1, 9007199254740991)
BEGIN;
INSERT INTO app.orders (customer_id, amount) VALUES (:customer, :n % 500);
UPDATE app.orders SET amount = amount + 1, status = 'paid' WHERE id = :order;
UPDATE app.customer SET name = 'n' || :n WHERE id = :customer;
INSERT INTO app.event VALUES (:n, date '2026-01-01' + (:n % 700)::int, 'load');
COMMIT;
"""


class Load:
    """pgbench writing to every table that changes, and how long its sessions wait behind the publish."""

    def __init__(self, db):
        self.db, self.folder = db, tempfile.mkdtemp()
        self.before = query("SELECT count(*) FROM app.orders", db)[0][0]
        with open(f"{self.folder}/writes.sql", "w") as file:
            file.write(WRITES.format(orders=LARGE))

    def __enter__(self):
        self.bench = subprocess.Popen(["pgbench", "-n", "-c", "8", "-j", "2", "-T", str(SECONDS), "--max-tries=20", "-l", "-f", f"{self.folder}/writes.sql", self.db],
                                      cwd=self.folder, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        self.stop, self.longest, self.behind = False, 0.0, ""
        self.watcher = threading.Thread(target=self._watch)
        self.watcher.start()
        time.sleep(2)
        return self

    def _watch(self):
        """Samples who waits behind a session that is neither pgbench's nor the harness's, directly or through other writers."""
        connection = connect(self.db)
        waiting = {}
        with connection.cursor() as cursor:
            while not self.stop:
                cursor.execute("SELECT pid, application_name, pg_blocking_pids(pid), query FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid() AND backend_type = 'client backend'")
                seen = {pid: (name, blockers, sql) for pid, name, blockers, sql in cursor.fetchall()}
                now, held = time.monotonic(), set()
                for pid, (name, blockers, _) in seen.items():
                    reached, todo = set(), list(blockers)
                    while todo:
                        if (other := todo.pop()) not in reached:
                            reached.add(other)
                            todo += seen.get(other, ("", [], ""))[1]
                    publishers = [p for p in reached if p in seen and seen[p][0] not in ("pgbench", "harness")]
                    if name == "pgbench" and publishers:
                        held.add(pid)
                        if now - waiting.setdefault(pid, now) > self.longest:
                            self.longest, self.behind = now - waiting[pid], " ".join(seen[publishers[0]][2].split())[:110]
                waiting = {pid: since for pid, since in waiting.items() if pid in held}
                time.sleep(0.02)
        connection.close()

    def __exit__(self, *_):
        check(self.bench.poll() is None, "the writers", "they stopped before the publish did: raise SECONDS")
        self.errors = self.bench.communicate()[1]  # it ends by itself: its log lacks the last transactions when it is stopped
        self.stop = True
        self.watcher.join()
        settled(self.db)
        latencies = []
        for name in os.listdir(self.folder):
            if name.startswith("pgbench_log"):
                with open(f"{self.folder}/{name}") as file:
                    latencies += [line.split() for line in file if len(line.split()) >= 6]
        self.slowest = max((int(line[2]) for line in latencies if line[2].isdigit()), default=0) / 1e6
        self.failed = sum(1 for line in latencies if not line[2].isdigit())
        self.written = len(latencies) - self.failed


def report(name, load, code, seconds, output):
    print(f"{name}: exit {code} in {seconds:.1f}s; {load.written} transactions written, {load.failed} failed; the slowest took {load.slowest:.2f}s; "
          f"the longest wait behind the publish was {load.longest:.2f}s" + (f", in: {load.behind}" if load.longest > 0.1 else ""))
    if code != 0:
        print("      " + failure(output).replace("\n", "\n      "))


def timed(db, *options):
    """One publish; again when the server chose it to end a deadlock with the writers, which takes nothing with it."""
    for attempt in range(1, 6):
        start = time.monotonic()
        code, output = publish(db, *options)
        if "40P01" not in output:
            break
        print(f"      attempt {attempt} met a deadlock")
        check(code == 1 and "Nothing was applied" in output, "a deadlock: what publish says", failure(output))
    return code, output, time.monotonic() - start


def sound(db, load, name):
    """No write that was acknowledged is lost, and the writers met no error but a lock the publish took first."""
    found = query("SELECT count(*) FROM app.orders", db)[0][0] - load.before
    check(found == load.written, f"{name}: the rows written", f"{load.written} acknowledged, {found} found")
    errors = {line for line in load.errors.splitlines() if "ERROR" in line}
    check(not errors and not load.failed, f"{name}: the writers", f"{load.failed} failed; {sorted(errors)[:5]}")


def busy():
    after = dump("reference")
    margin = 1.0  # what a statement itself may take once it has its lock, and the sampling

    for mode in (["--concurrently"], []):
        name = "under load" + (" with --concurrently" if mode else " without it (for comparison)")
        fresh("busy", "large")
        with Load("busy") as load:
            code, output, seconds = timed("busy", *mode)
        report(name, load, code, seconds, output)
        sound("busy", load, name)
        check(code == 0, f"{name}: publish", f"exit {code}: {failure(output)}")
        if mode:
            check(load.longest <= LOCK_TIMEOUT + margin, f"{name}: writers wait no longer than the lock timeout", f"{load.longest:.2f}s in {load.behind}")
        converges("busy", name, after, *mode)

    # A transaction that will not end, on one of the tables: the publish gives up at the timeout, and takes nothing with it.
    name = "behind a long transaction on a table"
    before = dump("large")
    fresh("busy", "large")
    with Load("busy") as load:
        holder = connect("busy")
        holder.cursor().execute("BEGIN; SELECT 1 FROM app.orders LIMIT 1")
        code, output, seconds = timed("busy", "--concurrently")
        holder.close()
    report(name, load, code, seconds, output)
    sound("busy", load, name)
    check(code == 1 and "a lock was not granted within --lock-timeout" in output, f"{name}: what publish says", f"exit {code}: {failure(output)}")
    check(load.longest <= LOCK_TIMEOUT + margin, f"{name}: writers wait no longer than the lock timeout", f"{load.longest:.2f}s in {load.behind}")
    check(dump("busy") == before, f"{name}: nothing is applied", difference(before, dump("busy")))
    converges("busy", name, after, "--concurrently")

    # An old snapshot, as a backup or a report holds: it blocks no ALTER, but a concurrent build waits for it.
    name = "behind an old snapshot"
    fresh("busy", "large")
    with Load("busy") as load:
        holder = connect("busy")
        holder.cursor().execute("BEGIN ISOLATION LEVEL REPEATABLE READ; SELECT 1")
        code, output, seconds = timed("busy", "--concurrently")
        holder.close()
    report(name, load, code, seconds, output)
    sound("busy", load, name)
    check(code == 1 and "after the commit failed" in output and "Dropped what it was building" in output, f"{name}: what publish says", f"exit {code}: {failure(output)}")
    check(load.longest <= LOCK_TIMEOUT + margin, f"{name}: writers wait no longer than the lock timeout", f"{load.longest:.2f}s in {load.behind}")
    converges("busy", name, after, "--concurrently")


def main():
    parts = sys.argv[1:] or ["faults", "load"]
    if unknown := set(parts) - {"faults", "load"}:
        raise SystemExit(f"unknown: {', '.join(unknown)} (faults, load)")
    os.makedirs(OUT, exist_ok=True)
    version = subprocess.run([HKMAST, "--version"], capture_output=True, text=True).stdout.strip()
    print(f"hkmast {version}, PostgreSQL {query('SHOW server_version')[0][0]}")
    query("CREATE DATABASE reference")
    psql("reference", "-f", f"{HERE}/v2/sql/schema.sql")
    if "faults" in parts:
        seed("small", SMALL)
        faults()
    if "load" in parts:
        seed("large", LARGE)
        busy()
    for gap in sorted(KNOWN):
        seen = met.get(gap, [])
        print(f"known {gap}: met {len(seen)} times" + (f", first at {seen[0][:420]}" if seen else ""))
        if not seen and "faults" in parts and not os.environ.get("ONLY"):
            check(False, gap, "it was not met: if it is fixed, take it out of KNOWN")
    print("PASSED" if not failures else f"FAILED: {failures} checks")
    sys.exit(1 if failures else 0)


if __name__ == "__main__":
    main()
