#!/usr/bin/env bash
# Checks scripts/next-version.sh against fixed commit lists. Exit code 1 on the first mismatch.
set -euo pipefail
here=$(dirname "$0")
tmp=$(mktemp)
trap 'rm -f "$tmp"' EXIT
fail=0

check() { # LAST EXPECTED MESSAGE...
  local last=$1 want=$2
  shift 2
  : > "$tmp"
  for m in "$@"; do printf '%s\0' "$m" >> "$tmp"; done
  local got
  got=$(bash "$here/next-version.sh" "$last" "$tmp")
  if [ "$got" != "$want" ]; then
    echo "FAIL: last=$last commits=[$*] want=[$want] got=[$got]"
    fail=1
  fi
}

check ""      "0.1.0" "fix: first"
check ""      ""      "docs: readme" "chore: tidy"
check "0.1.0" "0.1.1" "fix: crash" "docs: x"
check "0.1.0" "0.2.0" "fix: crash" "feat(ui): arrow"
check "0.1.3" "0.2.0" "feat!: new ini format"
check "1.2.3" "2.0.0" "feat!: new ini format"
check "1.2.3" "2.0.0" $'fix: x\n\nBREAKING CHANGE: hotkey syntax'
check "1.2.3" "1.3.0" "feat: save"
check "1.2.3" "1.2.4" "perf(capture): faster"
check "1.2.3" ""      "ci: workflow" "test: more"
check "1.2.3" ""      "feature: not conventional"
check ""      "0.1.0" "docs: a" $'\nfeat: as git log --format=%B%x00 separates commits'
check "0.1.0" "0.1.1" $'\n\nfix: leading blank lines'
check "0.6.1" "1.0.0" "docs: x" $'ci: y\n\nRelease-As: 1.0.0'
check "0.6.1" "2.0.0" $'docs: newest\n\nRelease-As: 2.0.0' $'docs: older\n\nRelease-As: 1.0.0'
check "0.6.1" "0.6.2" "fix: mentions Release-As: 9.9.9 in the subject only"

# Against this repository's own history: must not fail, whatever it prints.
bash "$here/next-version.sh" > /dev/null

[ $fail -eq 0 ] && echo "next-version: all checks passed"
exit $fail
