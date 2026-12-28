#!/usr/bin/env bash
# Checks this checkout's hkmast against a real hkmast project kept somewhere else (G-445): hand-written SQL, as its owner deploys it. See README.md.
#   reference: the project's own .sql files run with plain psql, so nothing below is judged by hkmast alone
#   build:     no errors and no warnings
#   publish:   into an empty database -> diff --exit-code 0 -> its dump (comments, owners and privileges included) is the reference's
#              -> again -> no object is made again
#   upgrade:   the last release publishes into an empty database, this build publishes over it -> the same checks
#   init:      init from the reference -> build -> diff --exit-code 0 against it
# Usage: project.sh <directory that holds hkmast.json, or pgproj.json, its name before 0.6.0>
#   BASE_VERSION=0.5.0   the release the upgrade starts from (default: the newest v* tag before HEAD); BASE_VERSION=none skips the upgrade
#   EXPECTED_WARNINGS=re build warnings to accept, as an extended regular expression (a call to an extension's function)
#   PG_IMAGE=postgres:18 the server; NO_BUILD=1 reuses the Linux build; KEEP=1 keeps the server
# Exits 1 when a check fails. The project is copied to work/realworld/project (not tracked) and never written to. No server publishes a host port.
set -u
export MSYS_NO_PATHCONV=1 PYTHONIOENCODING=utf-8
pf=hkmast.json; [ -f "${1:-}/$pf" ] || pf=pgproj.json
[ -f "${1:-}/$pf" ] || { echo "usage: project.sh <directory that holds hkmast.json>" >&2; exit 2; }
pw() { (cd "$1" && { pwd -W 2>/dev/null || pwd; }); }  # a Windows path under Git Bash, which docker, python, and dotnet need
project=$(pw "$1")
here=$(pw "$(dirname "$0")")
repo=$(pw "$here/../../..")
mkdir -p "$here/../work/realworld/rw-tools"
work=$(pw "$here/../work/realworld")
image=${RW_HKMAST_IMAGE:-mcr.microsoft.com/dotnet/runtime-deps:10.0}
net=rwproject; server=rwproject-pg
out="$work/project"; rm -rf "$out"; mkdir -p "$out/in"
cp -r "$project/." "$out/in/"

failed=0
check() { if [ "$2" = 0 ]; then echo "ok    $1"; else echo "FAIL  $1${3:+ ($3)}"; failed=1; fi; }

if [ "${NO_BUILD:-}" != 1 ]; then
  rm -rf "$work/rw-tools/hkmast-linux"
  dotnet publish "$repo/src/Hkmast.Cli" -f net11.0 -c Release -r linux-x64 --self-contained -o "$work/rw-tools/hkmast-linux" > "$work/rw-tools/publish.log" 2>&1 \
    || { echo "the Linux build failed: $work/rw-tools/publish.log" >&2; exit 2; }
fi

base=${BASE_VERSION:-$(git -C "$repo" describe --tags --abbrev=0 --match 'v*' HEAD 2>/dev/null | sed 's/^v//')}
if [ "${base:-none}" != none ]; then
  case "$base" in 0.[1-5].*) was=pgproj ;; *) was=hkmast ;; esac  # the name the release was published under
  archive="$was-$base-linux-x64.tar.gz"; url="https://github.com/HiddenKeyAdventures/hkmast/releases/download/v$base"
  if [ ! -d "$work/rw-tools/hkmast-$base" ]; then
    curl -sfL -o "$work/rw-tools/$archive" "$url/$archive" && curl -sfL -o "$work/rw-tools/SHA256SUMS-$base.txt" "$url/SHA256SUMS.txt" \
      && (cd "$work/rw-tools" && grep -E "[ *]$archive\$" "SHA256SUMS-$base.txt" | sha256sum -c --quiet -) \
      && mkdir "$work/rw-tools/hkmast-$base" && (cd "$work/rw-tools" && tar -xzf "$archive" -C "hkmast-$base" --strip-components=1) \
      || { echo "hkmast $base could not be downloaded and checked" >&2; rm -rf "$work/rw-tools/hkmast-$base"; exit 2; }
  fi
fi

cleanup() { [ "${KEEP:-}" = 1 ] || { docker rm -f -v "$server" >/dev/null 2>&1; docker network rm "$net" >/dev/null 2>&1; }; }
docker rm -f -v "$server" >/dev/null 2>&1; docker network rm "$net" >/dev/null 2>&1
trap cleanup EXIT
docker network create "$net" >/dev/null || exit 2
docker run -d --name "$server" --network "$net" -v "$work:/work:ro" -e POSTGRES_PASSWORD=qa "${PG_IMAGE:-postgres:18}" >/dev/null || exit 2
# Over TCP: the image's first, temporary server listens on its socket only.
ready=1; for _ in $(seq 60); do docker exec "$server" pg_isready -q -h 127.0.0.1 -U postgres && { ready=0; break; }; sleep 1; done
[ "$ready" = 0 ] || { echo "the server did not start" >&2; exit 2; }

run() { local tool=$1 exe=hkmast; shift; [ -f "$work/rw-tools/$tool/hkmast" ] || exe=pgproj; docker run --rm --network "$net" -v "$work:/work" -w /work "$image" "/work/rw-tools/$tool/$exe" "$@"; }
psqlc() { docker exec -i "$server" psql -X -q -U postgres "$@"; }
cs() { echo "Host=$server;Port=5432;Username=postgres;Password=qa;Database=$1;Timeout=60;Command Timeout=0"; }
dump() { docker exec "$server" pg_dump -U postgres -s "$1" > "$out/$1.sql" && python "$repo/tools/diffqa/norm.py" "$out/$1.sql" > "$out/$1.norm"; }
for db in published upgraded reference; do psqlc -c "CREATE DATABASE $db" || exit 2; done
pj=/work/project/in/$pf
echo "hkmast: $(run hkmast-linux --version 2>&1 | head -1); upgrade from: ${base:-none}; server: $(psqlc -At -c 'SHOW server_version')"

problems() { grep -E '\[(Warning|Error)\]' "$1" | { [ -n "${EXPECTED_WARNINGS:-}" ] && grep -vE "\[Warning\].*($EXPECTED_WARNINGS)" || cat; }; }
run hkmast-linux build --project "$pj" > "$out/build.log" 2>&1; code=$?
problems=$(problems "$out/build.log" | grep -c '')
check "build" "$((code + problems))" "exit $code, $problems warnings and errors"; problems "$out/build.log" | head -20

# publish <build> <database> <log>
publish() { run "$1" publish --project "$pj" --target-connection "$(cs "$2")" --execute > "$out/$3.log" 2>&1; }
# no_diff <database> <project file> <label>
no_diff() { run hkmast-linux diff --project "$2" --target-connection "$(cs "$1")" --exit-code > "$out/$1-diff.log" 2>&1; local code=$?; check "$3" "$code" "exit $code"; [ "$code" = 0 ] || grep -vE '^\s*$' "$out/$1-diff.log" | head -40; }
same_dump() { dump "$1" && diff "$out/reference.norm" "$out/$1.norm" > "$out/$1.diff"; local code=$?; check "$2" "$code" "< reference, > hkmast"; [ "$code" = 0 ] || cut -c1-240 "$out/$1.diff" | head -40; }
# Every constraint, index, trigger, routine, and relation with its OID: what a publish with nothing to do leaves alone.
oids() { psqlc -d "$1" -At -c "SELECT 'constraint', oid, conname FROM pg_constraint WHERE oid >= 16384 UNION ALL SELECT 'relation', oid, relname FROM pg_class WHERE oid >= 16384 AND relkind <> 't' AND relnamespace <> 'pg_toast'::regnamespace UNION ALL SELECT 'trigger', oid, tgname FROM pg_trigger WHERE oid >= 16384 AND NOT tgisinternal UNION ALL SELECT 'routine', oid, proname FROM pg_proc WHERE oid >= 16384 ORDER BY 1, 2"; }

publish hkmast-linux published publish; check "publish into an empty database" $? "see $out/publish.log"

# The reference, after the publish so that the pre-deploy script has made the roles. Each file is a transaction; one that needs an object of a later file waits
# for the next pass.
source_dir=$(python -c "import json,sys; print(json.load(open(sys.argv[1], encoding='utf-8-sig')).get('source', '.'))" "$out/in/$pf" | tr -d '\r')
(cd "$out/in/$source_dir" && find . -name '*.sql' | sort) > "$out/pending"
total=$(grep -c '' "$out/pending")
while [ -s "$out/pending" ]; do
  : > "$out/waiting"; : > "$out/reference.log"
  while IFS= read -r file <&3; do
    psqlc -d reference -v ON_ERROR_STOP=1 -1 -c 'SET check_function_bodies = off' -f "/work/project/in/$source_dir/$file" >> "$out/reference.log" 2>&1 </dev/null || echo "$file" >> "$out/waiting"
  done 3< "$out/pending"
  cmp -s "$out/pending" "$out/waiting" && break
  mv "$out/waiting" "$out/pending"
done
# What is left needs another file that needs it (two tables with foreign keys to each other): run statement by statement, until only "already exists" is left.
while [ -s "$out/pending" ]; do
  : > "$out/waiting"; : > "$out/reference.log"; before=$(psqlc -d reference -At -c "SELECT (SELECT count(*) FROM pg_class) + (SELECT count(*) FROM pg_constraint)")
  while IFS= read -r file <&3; do
    psqlc -d reference -c 'SET check_function_bodies = off' -f "/work/project/in/$source_dir/$file" 2>&1 </dev/null | grep 'ERROR:' | grep -vE 'already exists|multiple primary keys' >> "$out/reference.log"       && echo "$file" >> "$out/waiting"
  done 3< "$out/pending"
  mv "$out/waiting" "$out/pending"
  [ "$before" = "$(psqlc -d reference -At -c "SELECT (SELECT count(*) FROM pg_class) + (SELECT count(*) FROM pg_constraint)")" ] && break
done
left=$(grep -c '' "$out/pending")
[ "$total" -gt 0 ] || left=1
check "reference: psql runs the project's $total files" "$left" "$left did not run, so the dump checks prove nothing"; [ "$left" = 0 ] || grep ERROR "$out/reference.log" | head -20
dump reference

no_diff published "$pj" "diff after the publish"
same_dump published "the published database is the reference"
oids published > "$out/oids-1"
publish hkmast-linux published publish-2; check "publish again" $? "see $out/publish-2.log"
oids published > "$out/oids-2"
diff "$out/oids-1" "$out/oids-2" > "$out/oids.diff"; check "the second publish makes nothing again" $?; head -20 "$out/oids.diff"

if [ "${base:-none}" != none ]; then
  publish "hkmast-$base" upgraded "upgrade-$base"; check "publish with $base" $? "see $out/upgrade-$base.log"
  publish hkmast-linux upgraded upgrade; check "publish over it" $? "see $out/upgrade.log"
  no_diff upgraded "$pj" "diff after the upgrade"
  same_dump upgraded "the upgraded database is the reference"
fi

run hkmast-linux init --source-connection "$(cs reference)" --project /work/project/init/hkmast.json --output sql --force > "$out/init.log" 2>&1; check "init from the reference" $? "see $out/init.log"
run hkmast-linux build --project /work/project/init/hkmast.json > "$out/init-build.log" 2>&1; code=$?
problems=$(problems "$out/init-build.log" | grep -c '')
check "build of init's project" "$((code + problems))" "exit $code, $problems warnings and errors"; problems "$out/init-build.log" | head -20
no_diff reference /work/project/init/hkmast.json "diff of init's project"
[ "$failed" = 0 ] && echo "PASSED" || echo "FAILED (output in $out)"
exit "$failed"
