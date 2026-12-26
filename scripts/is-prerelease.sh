#!/usr/bin/env bash
# Gibt "true" aus, wenn der Versions-Tag eine Vorabversion ist, sonst "false".
# Vorabversion heißt: Tag mit Zusatz (z. B. v1.1.0-beta.1) ODER der Commit liegt (noch) nicht auf main,
# etwa ein Tag auf develop. So bekommt nur fertiger main-Stand ein vollwertiges Release und Docker-"latest".
# Aufruf in der CI nach einem Checkout mit voller Historie (fetch-depth: 0):
#   scripts/is-prerelease.sh "$GITHUB_REF_NAME"
set -euo pipefail

TAG="${1:?Tag fehlt, z. B. v1.1.0}"

# Zusatz im Tag → immer Vorabversion (das Kennzeichen "-notest" zählt nicht als Zusatz)
VERSION="${TAG%-notest}"
if [[ "$VERSION" == *-* ]]; then echo true; exit 0; fi

# main holen, falls der Checkout ihn nicht mitgebracht hat
git fetch --quiet origin main:refs/remotes/origin/main 2>/dev/null || true

# Commit des Tags auf main enthalten? Dann fertige Version, sonst Vorabversion
if git merge-base --is-ancestor "$(git rev-list -n 1 "$TAG")" origin/main 2>/dev/null; then
  echo false
else
  echo true
fi
