#!/usr/bin/env bash
# Tests scripts/ci-changed-areas.sh: for each list of changed paths, the areas
# reported as affected must be the expected ones.
set -euo pipefail

cd "$(dirname "$0")"

readonly ALL="swift kotlin dotnet python c"
failures=0

# expect "<areas>" <path>...
expect() {
  local expected="$1" actual
  shift
  actual="$(printf '%s\n' "$@" | ./ci-changed-areas.sh --stdin | { grep '=true$' || true; } | cut -d= -f1 | tr '\n' ' ')"
  actual="${actual% }"
  if [[ "$actual" != "$expected" ]]; then
    echo "FAIL: $* -> [$actual], expected [$expected]" >&2
    failures=$((failures + 1))
  fi
}

expect "swift" apple/Sources/AcaiaSDK/AcaiaScale.swift
expect "swift" Package.swift
expect "kotlin" android/acaia-sdk/build.gradle.kts
expect "dotnet" dotnet/src/Acaia.Sdk/AcaiaScale.cs
expect "python" python/pyproject.toml
expect "python" LICENSE
expect "python" NOTICE
expect "c" c/src/session.c
expect "kotlin c" android/README.md c/README.md README.md

# Something every SDK depends on runs every job.
expect "$ALL" protocol/vectors/checksum.json
expect "$ALL" protocol/acaia-open-protocol.md
expect "$ALL" .github/workflows/ci.yml
expect "$ALL" scripts/ci-changed-areas.sh
expect "$ALL" README.md protocol/vectors/frames.json

# Files outside the SDKs run none of their jobs.
expect "" README.md CONTRIBUTING.md scripts/test-ci-changed-areas.sh
expect "" ""

# A name that only begins like an SDK directory is not in it.
expect "" apple.txt pythonic/file c.md dotnetx/a androids/b

# An unknown base runs every job.
for base in "" 0000000000000000000000000000000000000000 not-a-commit; do
  actual="$(./ci-changed-areas.sh "$base" HEAD 2> /dev/null | grep -c '=true$' || true)"
  if [[ "$actual" != "5" ]]; then
    echo "FAIL: base '$base' -> $actual areas, expected 5" >&2
    failures=$((failures + 1))
  fi
done

if [[ "$failures" -gt 0 ]]; then
  echo "$failures test(s) failed." >&2
  exit 1
fi
echo "ok: ci-changed-areas.sh reports the expected areas."
