#!/usr/bin/env bash
# Checks that a tag is a version that can be released: 1.0.<date>.<time>, both UTC and without leading zeros
# in the time, such as 1.0.270105.7 for 5 January 2027 at 00:07. The changelog must have a heading for it.
# Usage: check-release-tag.sh <tag> <changelog>
set -euo pipefail

tag=$1 changelog=$2

fail() { echo "::error::$1 Nothing was published."; exit 1; }

[[ $tag =~ ^1\.0\.([0-9]{2})([0-9]{2})([0-9]{2})\.(0|[1-9][0-9]{0,3})$ ]] ||
    fail "The tag '$tag' is not a version like 1.0.$(date -u +%y%m%d).$((10#$(date -u +%H%M)))."

time=$(printf '%04d' "${BASH_REMATCH[4]}")
moment=$(date -u -d "20${BASH_REMATCH[1]}-${BASH_REMATCH[2]}-${BASH_REMATCH[3]} ${time:0:2}:${time:2}" +%s 2>/dev/null) ||
    fail "The tag '$tag' does not contain a date and time that exist."

# A version from the future would stay the newest one, whatever is released after it.
(( moment <= $(date -u +%s) + 300 )) || fail "The tag '$tag' is in the future. Versions use UTC."

grep -qF "## [$tag] - " "$changelog" || fail "$changelog has no heading for $tag."

echo "Releasing version $tag"
