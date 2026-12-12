#!/usr/bin/env bash
# Print the next SemVer from the Conventional Commits since the last v* tag.
# Prints nothing when no commit calls for a release (only docs, chore, ci, test, style, build).
#   next-version.sh                 read the last tag and the commits from git
#   next-version.sh LAST FILE       LAST version ("" = no tag yet), FILE of NUL-separated commit messages
# Rules: BREAKING CHANGE or "type!:" -> major (minor while 0.x); feat -> minor; fix, perf, refactor -> patch.
# A "Release-As: X.Y.Z" footer sets the version outright (newest such commit wins), e.g. to leave 0.x.
# The first release is 0.1.0.
set -euo pipefail

if [ $# -eq 2 ]; then
  last=$1
  messages() { cat "$2"; }
else
  last=$(git describe --tags --abbrev=0 --match 'v[0-9]*' 2>/dev/null || true)
  last=${last#v}
  messages() { git log --format='%B%x00' ${last:+"v$last..HEAD"}; }
fi

level=0 # 0 none, 1 patch, 2 minor, 3 major
release_as=""
while IFS= read -r -d '' msg; do
  msg=${msg#"${msg%%[![:space:]]*}"} # git log puts a newline after each NUL
  if [[ -z $release_as && $msg =~ (^|$'\n')Release-As:\ *([0-9]+\.[0-9]+\.[0-9]+) ]]; then
    release_as=${BASH_REMATCH[2]}
  fi
  subject=${msg%%$'\n'*}
  if [[ $subject =~ ^[a-z]+(\([^\)]*\))?!: ]] || [[ $msg == *"BREAKING CHANGE"* ]]; then
    l=3
  elif [[ $subject =~ ^feat(\([^\)]*\))?: ]]; then
    l=2
  elif [[ $subject =~ ^(fix|perf|refactor)(\([^\)]*\))?: ]]; then
    l=1
  else
    l=0
  fi
  (( l > level )) && level=$l
done < <(messages "$@")

if [ -n "$release_as" ]; then
  echo "$release_as"
  exit 0
fi
(( level == 0 )) && exit 0
if [ -z "$last" ]; then
  echo "0.1.0"
  exit 0
fi
IFS=. read -r major minor patch <<< "$last"
if (( level == 3 && major == 0 )); then level=2; fi
case $level in
  3) echo "$((major + 1)).0.0" ;;
  2) echo "$major.$((minor + 1)).0" ;;
  1) echo "$major.$minor.$((patch + 1))" ;;
esac
