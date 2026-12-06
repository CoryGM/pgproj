#!/usr/bin/env bash
# Schema-history replay (G-418): publish over a database that already exists, as users do, with real changes. For each project below, a run of
# consecutive commits that changed its schema file; for each commit, the file is loaded into a source database, scaffolded with `init` (the project a
# user would have), and published into an empty database. For each pair of neighbouring commits n and n+1, n's database is copied, a row is loaded
# into each table it can fill, and n+1's project is published over it. Then:
#   - the dump (`pg_dump --schema-only`, without owners and privileges) matches a fresh publish of n+1;
#   - `diff --exit-code` against it is 0 (a second publish would change nothing);
#   - every table both versions have keeps its rows, or the dry run warned about it.
# Usage: history.sh [project ...]   (discourse, osm, gitlab; none means all). NO_BUILD=1 reuses the Linux build; KEEP=1 leaves the servers.
#
# The files are other projects' work, under their own licences: they are downloaded into tools/diffqa/work/realworld/hist-data (not tracked), each
# pinned to its commit and checked against its SHA-256. No server publishes a host port: the servers and pgproj (the self-contained linux-x64 build of
# this checkout, run in a container) share the Docker network $RW_HIST_NETWORK (default rwhist), removed at the end with the servers and their volumes.
# Needs Docker, the .NET SDK, curl, sha256sum, and Git Bash on Windows. Output: tools/diffqa/work/realworld/hist-out, and hist-out/report.md.
set -u
export MSYS_NO_PATHCONV=1
pw() { (cd "$1" && { pwd -W 2>/dev/null || pwd; }); }  # a Windows path under Git Bash, which docker and dotnet need
here=$(pw "$(dirname "$0")")
repo=$(pw "$here/../../..")
mkdir -p "$here/../work/realworld/hist-data" "$here/../work/realworld/rw-tools"
work=$(pw "$here/../work/realworld")   # mounted at /work in the pgproj container
data="$work/hist-data"
out="$work/hist-out"; cout=/work/hist-out
net=${RW_HIST_NETWORK:-rwhist}
image=${RW_PGPROJ_IMAGE:-mcr.microsoft.com/dotnet/runtime-deps:10.0}

# project | repository | file | server | the commits, oldest first, each with the SHA-256 of the file at it (pinned 2026-12-06)
projects=(
"discourse|discourse/discourse|db/structure.sql|rwh_pg18|\
3e830cf9ac00c0ba84bcc38627a2a647f46e6b43:894910a9951caa954038d618b8902ebcf0abf27e33fefe4258c3d40e2a42e086 \
0c4e703c4b7c3db2402537def2635e2c2d1c9b45:9b7c6940ecbb65835ab62c1c9a195ac673e11e2543c2f021f7b898e713690569 \
460e972fe000d9480f8591b4ba23d62e42862b94:df719345d00734e17624a3328b06d9ac71b8fffa3595784747474dbd6acc505f \
765610845e51ca4284ff8b9ad8af3143d19fed06:dfaa2e4f31ee92d6cb0ab7fa97d5791d642dd0760f847a514ff86423711e343d \
6cdb3b0eb5024cb25b30789b578c33cbea512cf4:b5d95f655d5faa9ea33d1796cb185e311e53607e1d5ea0c442b593b5e6adf5c8 \
8b6d783806466e3ebdaa1aadd7e1bcb1795b1bee:0b4ceec867e015b52554607392655b15baad6ea6e47adab26e99ae844e76fe1e \
8e75f6fb8edbfae04cd2fab18d50c442a4cbcc3f:a1b36d2bf4c48c380bb0fa9e60f3e11834338e1c925e39d40164fc7ba5122b3a \
cb7d0b7c0754384ded08a154fd3152dd3c4c104d:fc3455c07dbb4d1266cc7dcd0c9e3ed278de5ae3c644f8762f12d54a5fac58b6"
"osm|openstreetmap/openstreetmap-website|db/structure.sql|rwh_postgis|\
db9792894d77dd947d690d0fb6ac7f30ebb8d73d:df4e16a0c34e38f42dcd7cd8f351426aae45c1f35c4ec245eb8e27fa647d0d27 \
a1e0b7faa4eac18db7841f90d77ef2b106350630:6dc8b8e93d2a0016c2854426208efa500954427be199323240fc0c9f35ac6b84 \
4e3d84049d8bcc70b58ed9c20e7c23cb870d2909:818cefc3362387256d5859aceb32580737f3656634058698122f644551d032bd \
ff1ff4fcf961b1e93db313cbc103efdebd8ea39f:ed4a0015e4fd701f7e35c983d749c9384aa02b9824bedff4b35382b66c8a4d84 \
07e09fa21987c7e4692d9259d3370fbfc77389fa:ab9bc96f8dce6827cdf40ceb165cc7b55e993ab0ae0200cf4e7c133883ff5a05 \
88109d9777902b7c3da176ca9b06013f9e81ec47:b13d5aaca98eccf03e7d7c5a64e248e753d0d4707002dafa68183c25ea91dc9a \
192394b35ba2725b32315c5bc3722cae95661bef:daca3633ffcec2cdaab81c139ba9ac6e2ab4ddb738810e2ef04c903aa7e2db00 \
0c670dc30d07216b7a710cd2b55f6862cc965bf5:03af93b343cb8c4b91059d77cf1df30bc282d33625874e91f9ab0f65438e8d39"
"gitlab|gitlabhq/gitlabhq|db/structure.sql|rwh_pg18|\
89a7f30c943b261b0229e4d864e3037e87007abd:dbd594bfaab1966008fc501d7c2998eb2dd016cd9f9e08b1f14765deb4f72a3e \
22796654cc6f62a952444bb6feff1c4b24543fdf:be7f2d0f0c80cbcba9fa0b4576900ff1cbd1359129081732651d5b6314d06058 \
99bd6a494f64abb863e047b64a2b44f7d9b7e615:f47a823ea4df7625ca42185a7a7907b038bbcbab3646bbad95bdfe04a00c643a \
be7fc65521e246fb0416f2321e054620469385b3:08dd7d73c79ba0538f34c3ffe5da8d18377983ba8b19dea13ac85c7c12cfaf75 \
a21ef69411ad819a49505076a5a0aa5208a74cc5:767bf77b1506e8ca7610f525ca1e45487840f3bd1b28ef3b65d5d00e84f25120 \
70867a68ddc5c31aaeda023050e36c67b626a68a:28d2c4b432cb0ff926ed99da13c981a7a99be5ac081ff9928bb69d61749e1ebb"
)

WANT=("$@")
selected() { [ ${#WANT[@]} -eq 0 ] && return 0; for w in "${WANT[@]}"; do [ "$w" = "$1" ] && return 0; done; return 1; }

# Fetch and check every file first, so a run never tests bytes other than the pinned ones.
for row in "${projects[@]}"; do
  IFS='|' read -r name repository path server commits <<<"$row"
  selected "$name" || continue
  mkdir -p "$data/$name"
  for pin in $commits; do
    commit=${pin%%:*}; sha=${pin##*:}; file="$data/$name/$commit.sql"
    if [ ! -s "$file" ] || [ "$(sha256sum "$file" | cut -d' ' -f1)" != "$sha" ]; then
      curl -sfL -m 300 -o "$file" "https://raw.githubusercontent.com/$repository/$commit/$path" || { echo "fetch failed: $name $commit" >&2; exit 1; }
    fi
    got=$(sha256sum "$file" | cut -d' ' -f1)
    [ "$got" = "$sha" ] || { echo "MISMATCH $name $commit: expected $sha, got $got" >&2; exit 1; }
  done
  echo "ok $name: $(echo $commits | wc -w) files"
done

if [ "${NO_BUILD:-}" != 1 ] || [ ! -f "$work/rw-tools/pgproj-linux/pgproj" ]; then
  rm -rf "$work/rw-tools/pgproj-linux"
  dotnet publish "$repo/src/PgProj.Cli" -f net11.0 -c Release -r linux-x64 --self-contained -o "$work/rw-tools/pgproj-linux" > "$work/rw-tools/publish.log" 2>&1 \
    || { echo "the Linux build failed: $work/rw-tools/publish.log" >&2; exit 1; }
fi
pgproj() { docker run --rm --network "$net" -v "$work:/work" -w /work "$image" /work/rw-tools/pgproj-linux/pgproj "$@"; }

rm -rf "$out"; mkdir -p "$out"
docker rm -f -v rwh_pg18 rwh_postgis >/dev/null 2>&1
docker network rm "$net" >/dev/null 2>&1
docker network create "$net" >/dev/null
echo "pgproj: $(pgproj --version 2>&1 | head -1)"
# GitLab needs a larger lock table than the default (G-280).
docker run -d --name rwh_pg18 --network "$net" -e POSTGRES_PASSWORD=qa pgvector/pgvector:pg18 -c max_locks_per_transaction=256 >/dev/null
docker run -d --name rwh_postgis --network "$net" -e POSTGRES_PASSWORD=qa postgis/postgis:17-3.5 >/dev/null
for c in rwh_pg18 rwh_postgis; do until docker exec $c pg_isready -U postgres >/dev/null 2>&1; do sleep 2; done; done; sleep 5

cs() { echo "Host=$2;Port=5432;Username=postgres;Password=qa;Database=$1;Timeout=60;Command Timeout=0"; }
psqlc() { local c=$1; shift; docker exec -i "$c" psql -U postgres -v ON_ERROR_STOP=0 -q "$@"; }
norm() { python "$repo/tools/diffqa/norm.py" "$1"; }
dump() { docker exec "$1" pg_dump -U postgres -s -O -x "$2"; }
db() { echo "h_${1}_$2"; }  # h_<project>_<label>, within PostgreSQL's 63 bytes

# One row in each table it can fill, with foreign keys not checked (session_replication_role = replica), a value for each NOT NULL column without a
# default from its type; a table it cannot fill is skipped. Partitions are filled through their parent.
read -r -d '' fill_rows <<'SQL'
SET session_replication_role = replica;
DO $fill$
DECLARE r record; c record; cols text[]; vals text[]; v text; filled int := 0; skipped int := 0;
BEGIN
  FOR r IN SELECT cl.oid, format('%I.%I', n.nspname, cl.relname) AS t FROM pg_class cl JOIN pg_namespace n ON n.oid = cl.relnamespace
           WHERE cl.relkind IN ('r', 'p') AND NOT cl.relispartition AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_%'
             AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.objid = cl.oid AND d.deptype = 'e')
           ORDER BY 2
  LOOP
    cols := '{}'; vals := '{}';
    FOR c IN SELECT a.attname, a.atttypid, format_type(a.atttypid, a.atttypmod) AS typ, t.typcategory, t.typtype, t.typname
             FROM pg_attribute a JOIN pg_type t ON t.oid = a.atttypid
             WHERE a.attrelid = r.oid AND a.attnum > 0 AND NOT a.attisdropped AND a.attnotnull AND NOT a.atthasdef AND a.attidentity = '' AND a.attgenerated = ''
    LOOP
      v := CASE
        WHEN c.typname IN ('uuid') THEN 'gen_random_uuid()'
        WHEN c.typname IN ('json', 'jsonb') THEN '''{}'''
        WHEN c.typname IN ('time', 'timetz') THEN '''00:00:00'''
        WHEN c.typname = 'interval' THEN '''1 day'''
        WHEN c.typname = 'bytea' THEN '''\x00'''
        WHEN c.typname IN ('inet', 'cidr') THEN '''127.0.0.1'''
        WHEN c.typname = 'macaddr' THEN '''00:00:00:00:00:00'''
        WHEN c.typname = 'hstore' THEN ''''''
        WHEN c.typtype = 'e' THEN quote_literal((SELECT e.enumlabel FROM pg_enum e WHERE e.enumtypid = c.atttypid ORDER BY e.enumsortorder LIMIT 1))
        WHEN c.typcategory = 'A' THEN '''{}'''
        WHEN c.typcategory = 'N' THEN '1'
        WHEN c.typcategory = 'B' THEN 'true'
        WHEN c.typcategory = 'D' THEN '''2000-01-01'''
        WHEN c.typcategory = 'S' THEN '''x'''
        ELSE NULL END;
      cols := cols || quote_ident(c.attname);
      vals := vals || coalesce(v || '::' || c.typ, 'NULL');
    END LOOP;
    BEGIN
      IF cardinality(cols) = 0 THEN
        EXECUTE format('INSERT INTO %s DEFAULT VALUES', r.t);
      ELSE
        EXECUTE format('INSERT INTO %s (%s) VALUES (%s)', r.t, array_to_string(cols, ', '), array_to_string(vals, ', '));
      END IF;
      filled := filled + 1;
    EXCEPTION WHEN others THEN skipped := skipped + 1;
    END;
  END LOOP;
  RAISE NOTICE 'rows: % tables filled, % skipped', filled, skipped;
END $fill$;
SQL

# schema.table and its row count, for every table the fill step could reach (partitioned tables counted through their partitions).
read -r -d '' count_rows <<'SQL'
SELECT format('%I.%I', n.nspname, cl.relname) || ' ' ||
       (xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM %I.%I', n.nspname, cl.relname), false, true, '')))[1]::text
FROM pg_class cl JOIN pg_namespace n ON n.oid = cl.relnamespace
WHERE cl.relkind IN ('r', 'p') AND NOT cl.relispartition AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_%'
  AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.objid = cl.oid AND d.deptype = 'e')
ORDER BY 1;
SQL

printf '%s\n' "$fill_rows" > "$out/fill.sql"; printf '%s\n' "$count_rows" > "$out/count.sql"
for c in rwh_pg18 rwh_postgis; do docker cp "$out/fill.sql" "$c:/tmp/fill.sql" >/dev/null; docker cp "$out/count.sql" "$c:/tmp/count.sql" >/dev/null; done
report="$out/report.md"
{ echo "# Schema-history replay"; echo; echo "pgproj: $(pgproj --version 2>&1 | head -1)"; echo; } > "$report"

for row in "${projects[@]}"; do
  IFS='|' read -r name repository path server commits <<<"$row"
  selected "$name" || continue
  echo "=== $name"
  { echo "## $name ($repository \`$path\`)"; echo;
    echo "| pair | publish over | diff --exit-code | dump vs fresh n+1 | tables filled | rows lost (warned) | dry-run warnings |";
    echo "|---|---|---|---|---|---|---|"; } >> "$report"
  i=0; prev=""
  for pin in $commits; do
    commit=${pin%%:*}; short=${commit:0:8}; d="$out/$name/$short"; cd_="$cout/$name/$short"; mkdir -p "$d"
    src=$(db "$name" "${short}_src"); fresh=$(db "$name" "${short}_fresh")
    for x in $src $fresh; do psqlc $server -c "DROP DATABASE IF EXISTS $x WITH (FORCE);" >/dev/null 2>&1; psqlc $server -c "CREATE DATABASE $x;" >/dev/null; done
    docker cp "$data/$name/$commit.sql" "$server:/tmp/h.sql" >/dev/null
    psqlc $server -d $src -f /tmp/h.sql > "$d/load.log" 2>&1
    pgproj init --source-connection "$(cs $src $server)" --project "$cd_/init/pgproj.json" --output sql --force > "$d/init.log" 2>&1; ie=$?
    pgproj publish --project "$cd_/init/pgproj.json" --target-connection "$(cs $fresh $server)" --execute --allow-destructive --allow-superuser-statements > "$d/fresh.log" 2>&1; fe=$?
    dump $server $fresh > "$d/fresh_raw.sql" 2>/dev/null; norm "$d/fresh_raw.sql" > "$d/fresh.norm"
    echo "$short: load errors $(grep -ci 'error' "$d/load.log"), init exit $ie, fresh publish exit $fe"
    if [ -n "$prev" ]; then
      pd="$out/$name/$prev"; over=$(db "$name" "${prev}_${short}")
      psqlc $server -c "DROP DATABASE IF EXISTS $over WITH (FORCE);" >/dev/null 2>&1
      psqlc $server -c "CREATE DATABASE $over TEMPLATE $(db "$name" "${prev}_fresh");" > "$d/over-create.log" 2>&1
      psqlc $server -d $over -f /tmp/fill.sql > "$d/fill.log" 2>&1
      filled=$(sed -nE 's/.*rows: ([0-9]+) tables filled, ([0-9]+) skipped.*/\1, \2 skipped/p' "$d/fill.log" | head -1)
      psqlc $server -d $over -At -f /tmp/count.sql 2>&1 | LC_ALL=C sort > "$d/rows-before.txt"
      pgproj publish --project "$cd_/init/pgproj.json" --target-connection "$(cs $over $server)" --dry-run --allow-destructive --allow-superuser-statements > "$d/over-dryrun.log" 2>&1
      warnings=$(grep -ci 'warning' "$d/over-dryrun.log")
      pgproj publish --project "$cd_/init/pgproj.json" --target-connection "$(cs $over $server)" --execute --allow-destructive --allow-superuser-statements > "$d/over.log" 2>&1; oe=$?
      pgproj diff --project "$cd_/init/pgproj.json" --target-connection "$(cs $over $server)" --exit-code > "$d/over-diff.log" 2>&1; de=$?
      dump $server $over > "$d/over_raw.sql" 2>/dev/null; norm "$d/over_raw.sql" > "$d/over.norm"
      diff "$d/fresh.norm" "$d/over.norm" > "$d/over-vs-fresh.diff"; dl=$(grep -c '^[<>]' "$d/over-vs-fresh.diff")
      psqlc $server -d $over -At -f /tmp/count.sql 2>&1 | LC_ALL=C sort > "$d/rows-after.txt"
      # A table in both versions with fewer rows afterwards; (warned) when the dry run names it.
      lost=$(LC_ALL=C join "$d/rows-before.txt" "$d/rows-after.txt" | awk '$3 < $2 { print $1 }')
      lostn=0; warnedn=0
      for t in $lost; do lostn=$((lostn + 1)); grep -qF "$t" "$d/over-dryrun.log" && warnedn=$((warnedn + 1)); echo "$t" >> "$d/rows-lost.txt"; done
      echo "  $prev -> $short: publish over exit $oe, diff --exit-code $de, dump vs fresh $dl lines, filled $filled, rows lost in $lostn tables ($warnedn warned), $warnings warnings"
      echo "| $prev → $short | $oe | $de | $dl lines | $filled | $lostn ($warnedn) | $warnings |" >> "$report"
      psqlc $server -c "DROP DATABASE IF EXISTS $over WITH (FORCE);" >/dev/null 2>&1
      psqlc $server -c "DROP DATABASE IF EXISTS $(db "$name" "${prev}_src") WITH (FORCE);" -c "DROP DATABASE IF EXISTS $(db "$name" "${prev}_fresh") WITH (FORCE);" >/dev/null 2>&1
    fi
    prev=$short; i=$((i + 1))
  done
  echo >> "$report"
done
[ "${KEEP:-}" = 1 ] || { docker rm -f -v rwh_pg18 rwh_postgis >/dev/null 2>&1; docker network rm "$net" >/dev/null 2>&1; }
echo "report: $report"
echo ALLDONE
