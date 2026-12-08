#!/usr/bin/env bash
# Makes, from the repositories in <site dir> (packaging/linux/build-repository.sh), the small site that Azure Static Web Apps serves at
# https://packages.hiddenkeyadventures.com (G-449): everything but the packages, and a staticwebapp.config.json that redirects each package's address
# to the same file on its GitHub Release. apt and dnf follow the redirect and check the file against the signed indexes as usual. The free plan holds
# 250 MB, and the packages are more than twice that.
#
# <stable dir> and <testing dir> are the ones collect-releases.sh filled, with its urls.tsv. A package that is not byte for byte the released one (an
# .rpm signed as it went in) would fail that check on every machine, so it stops the script.
#
# Usage: packaging/linux/build-redirect-site.sh <site dir> <output dir> <stable dir> <testing dir>
set -euo pipefail

usage="usage: build-redirect-site.sh <site dir> <output dir> <stable dir> <testing dir>"
site="${1:?$usage}"
out="${2:?$usage}"
stable="${3:?$usage}"
testing="${4:?$usage}"

rm -rf "$out"
mkdir -p "$out"
cp -r "$site/." "$out/"
rm -f "$out/.nojekyll"

routes=()
while IFS= read -r path; do
    name="$(basename "$path")"
    source=""
    for dir in "$stable" "$testing"; do
        if [[ -f "$dir/$name" ]]; then source="$dir"; break; fi
    done
    [[ -n "$source" ]] || { echo "$name is in neither $stable nor $testing" >&2; exit 1; }
    cmp -s "$out/$path" "$source/$name" || { echo "$path is not the file on the GitHub Release" >&2; exit 1; }
    url="$(awk -F '\t' -v name="$name" '$1 == name { print $2; exit }' "$source/urls.tsv")"
    [[ "$url" == https://github.com/*/releases/download/*/"$name" ]] || { echo "no release address for $name (found '$url')" >&2; exit 1; }
    routes+=("    { \"route\": \"/$path\", \"redirect\": \"$url\", \"statusCode\": 302 }")
    rm "$out/$path"
done < <(cd "$out" && find apt rpm -type f \( -name '*.deb' -o -name '*.rpm' \) | sort)
[[ ${#routes[@]} -gt 0 ]] || { echo "$site has no packages" >&2; exit 1; }

{
    echo '{'
    echo '  "routes": ['
    for i in "${!routes[@]}"; do
        if (( i < ${#routes[@]} - 1 )); then echo "${routes[$i]},"; else echo "${routes[$i]}"; fi
    done
    echo '  ]'
    echo '}'
} > "$out/staticwebapp.config.json"
size="$(wc -c < "$out/staticwebapp.config.json")"
(( size <= 20000 )) || { echo "staticwebapp.config.json is $size bytes; Azure takes 20 KB" >&2; exit 1; }
echo "redirect site built in $out (${#routes[@]} packages redirected, $(du -sh "$out" | cut -f1))"
