#!/bin/bash
# Copyright 2026 Acaia Corp.
# SPDX-License-Identifier: Apache-2.0
#
# Checks that shared libraries export only the functions the public headers declare, so that
# internal functions cannot clash with the symbols of an application or be called by it.
#
# Usage: check_exports.sh <include directory> <shared library>...
set -eu

include_dir="$1"
shift

public="$(mktemp)"
trap 'rm -f "$public"' EXIT

# The functions the headers declare: names followed by "(" outside comments.
grep -hvE '^[[:space:]]*(\*|/\*|//)' "$include_dir"/acaia/*.h |
  grep -oE '\bacaia_[a-z0-9_]+\(' | tr -d '(' | sort -u > "$public"

status=0
for library in "$@"; do
  exported="$(nm -D --defined-only "$library" | awk '$2 ~ /^[TDBRVW]$/ {print $3}' | sort -u)"
  if [ -z "$exported" ]; then
    echo "$library: exports nothing"
    status=1
    continue
  fi
  extra="$(comm -23 <(echo "$exported") "$public")"
  if [ -n "$extra" ]; then
    echo "$library exports symbols that are not public API:"
    echo "$extra" | sed 's/^/  /'
    status=1
  else
    echo "$library: $(echo "$exported" | wc -l | tr -d ' ') symbols, all public"
  fi
done
exit "$status"
