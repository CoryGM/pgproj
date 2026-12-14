#!/usr/bin/env bash
# Publishes to a database that is being written to, and to one whose connection or server dies partway (G-420). See README.md.
# Usage: run.sh [faults] [load]      both when none is named
#   PG_IMAGE=postgres:14   the server; NO_BUILD=1 reuses the Linux build; ONLY='cut 12' runs one fault; KEEP=1 keeps the server and its databases
# Exits 1 when a check fails. No server publishes a host port, and everything it makes but the image is removed at the end.
set -u
export MSYS_NO_PATHCONV=1
pw() { (cd "$1" && { pwd -W 2>/dev/null || pwd; }); }  # a Windows path under Git Bash, which docker and dotnet need
here=$(pw "$(dirname "$0")"); repo=$(pw "$here/../../..")
mkdir -p "$here/../work/faults"; work=$(pw "$here/../work/faults")
net=pgprojfaults; server=pgprojfaults-pg; image=pgproj-faults
if [ "${NO_BUILD:-}" != 1 ]; then
  rm -rf "$work/pgproj"
  dotnet publish "$repo/src/PgProj.Cli" -f net11.0 -c Release -r linux-x64 --self-contained -o "$work/pgproj" > "$work/build.log" 2>&1 \
    || { echo "the Linux build failed: $work/build.log" >&2; exit 2; }
fi
docker build -q -t "$image" "$here" >/dev/null || exit 2
clean() { docker rm -f -v "$server" >/dev/null 2>&1; docker network rm "$net" >/dev/null 2>&1; }
clean; [ "${KEEP:-}" = 1 ] || trap clean EXIT
docker network create "$net" >/dev/null || exit 2
docker run -d --name "$server" --network "$net" --shm-size 256m -e POSTGRES_PASSWORD=qa "${PG_IMAGE:-postgres:18}" \
  -c max_connections=60 -c fsync=off -c log_lock_waits=on -c deadlock_timeout=200ms >/dev/null || exit 2
docker run --rm --network "$net" -v "$here:/harness:ro" -v "$work:/work" -e PGHOST="$server" -e PGUSER=postgres -e PGPASSWORD=qa -e ONLY="${ONLY:-}" \
  "$image" python3 -u /harness/faults.py "$@"
