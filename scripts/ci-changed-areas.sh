#!/usr/bin/env bash
# Prints which SDKs a change affects, so that CI can skip the jobs of the others.
#
# Usage:
#   ci-changed-areas.sh <base> <head>   the files that differ between the merge
#                                       base of the two commits and <head>
#   ci-changed-areas.sh --stdin         the file paths on standard input, one per
#                                       line (used by the tests of this script)
#
# Output: one line for each area, such as "swift=true", in the form that
# $GITHUB_OUTPUT takes. The areas are swift, kotlin, dotnet, python, and c.
#
# Every area is true when the change touches something all SDKs depend on (the
# protocol specification and test vectors, the workflows, or this script), and
# when the changed files cannot be determined: an unknown or all-zero <base>,
# as on the first push of a branch. Running too much is safe; skipping a job
# that should run is not.
set -euo pipefail

readonly AREAS="swift kotlin dotnet python c"

# Prints the areas a path belongs to, or "all".
areas_of() {
  case "$1" in
    protocol/* | .github/workflows/* | scripts/ci-changed-areas.sh) echo all ;;
    apple/* | Package.swift | Package.resolved) echo swift ;;
    android/*) echo kotlin ;;
    dotnet/*) echo dotnet ;;
    python/*) echo python ;;
    c/*) echo c ;;
    # The Python package ships copies of these files, and CI compares them.
    LICENSE | NOTICE) echo python ;;
    *) ;;
  esac
}

# Prints the changed paths, or fails when they cannot be determined.
changed_files() {
  local base="$1" head="$2"
  [[ -n "$base" && ! "$base" =~ ^0+$ ]] || return 1
  git cat-file -e "$base^{commit}" 2> /dev/null || return 1
  git diff --name-only "$base...$head"
}

main() {
  local files affected=" " path area
  if [[ "${1:-}" == "--stdin" ]]; then
    files="$(cat)"
  elif ! files="$(changed_files "${1:-}" "${2:-HEAD}")"; then
    echo "warning: cannot determine the changed files; running every job." >&2
    affected=" all "
  fi

  while IFS= read -r path; do
    [[ -n "$path" ]] || continue
    for area in $(areas_of "$path"); do
      affected="$affected$area "
    done
  done <<< "${files:-}"

  for area in $AREAS; do
    if [[ "$affected" == *" all "* || "$affected" == *" $area "* ]]; then
      echo "$area=true"
    else
      echo "$area=false"
    fi
  done
}

main "$@"
