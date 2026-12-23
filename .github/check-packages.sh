#!/usr/bin/env bash
# Checks that a release is complete: the expected number of packages, all with the same version, and
# only depending on RoslynRules packages of that same version.
# Usage: check-packages.sh <folder> <version> <number of packages>
set -euo pipefail

folder=$1 version=$2 expected=$3 failed=0 count=0

for package in "$folder"/*.nupkg; do
    count=$((count + 1))
    name=$(basename "$package")
    if [[ $name != *."$version".nupkg ]]; then
        echo "::error::$name does not have version $version"
        failed=1
    fi

    nuspec=$(unzip -p "$package" '*.nuspec')
    while read -r dependency; do
        if [[ -n $dependency && $dependency != *"version=\"$version\""* ]]; then
            echo "::error::$name needs another version: $dependency"
            failed=1
        fi
    done <<< "$(grep -oE '<dependency id="RoslynRules[^>]*' <<< "$nuspec" || true)"
done

if [[ $count -ne $expected ]]; then
    echo "::error::Expected $expected packages, found $count"
    failed=1
fi

[[ $failed -eq 0 ]] && echo "$count packages, all version $version"
exit $failed
