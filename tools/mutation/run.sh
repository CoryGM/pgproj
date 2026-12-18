#!/usr/bin/env bash
# Mutation testing with Stryker.NET (G-421). Usage:
#
#   tools/mutation/run.sh diff                 # Hkmast.Diff, with every unit test project that reaches it
#   tools/mutation/run.sh deploy | semantics
#   CONCURRENCY=6 tools/mutation/run.sh diff   # fewer parallel test sessions (default: half the cores)
#   tools/mutation/run.sh diff -m '**/DiffEngine.cs{1000..2000}'   # more Stryker options (here a character span of one file)
#
# The report goes to artifacts/mutation/<project>-<UTC time>/reports/ (mutation-report.html and .json). Survivors are triaged:
# real untested behaviour gets a test; an equivalent mutant gets a `// Stryker disable once <mutator> : <reason>` comment. The
# Docker suite is not used: it is far too slow to run per mutant. See DEVELOPING.md, "Mutation testing".
set -euo pipefail

target="${1:-}"
case "$target" in
  diff) project=Diff ;;
  deploy) project=Deploy ;;
  semantics) project=Semantics ;;
  *) echo "usage: $0 diff|deploy|semantics [stryker options]" >&2; exit 2 ;;
esac
shift

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cores="$(getconf _NPROCESSORS_ONLN 2>/dev/null || echo 4)"
concurrency="${CONCURRENCY:-$(( cores > 1 ? cores / 2 : 1 ))}"
out="$root/artifacts/mutation/$target-$(date -u +%Y%m%dT%H%M%SZ)"

cd "$root"
dotnet tool restore >/dev/null
cd "src/Hkmast.$project.Tests" # Stryker runs from a test project's directory
dotnet stryker --config-file "$root/tools/mutation/$target.json" --concurrency "$concurrency" --output "$out" "$@"
echo "Report: $out/reports/mutation-report.html"
