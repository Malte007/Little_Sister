#!/usr/bin/env bash
# Räumt alte Vorabversionen (Betas) auf: Die neuesten KEEP Beta-Releases bleiben, ältere werden gelöscht,
# ebenso deren Docker-Images in ghcr.io. Fertige Versionen (keine Vorabversion) werden nie angefasst,
# Git-Tags bleiben stehen. Läuft in der CI nach jedem Release.
#   GH_TOKEN  Token mit contents:write (Releases) und Admin-Recht am Paket (Images)
#   REPO      owner/repo, z. B. Malte007/Little_Sister
#   IMAGE     Image ohne Registry, z. B. malte007/little_sister (leer = keine Images löschen)
#   KEEP      Anzahl Betas, die bleiben (Standard 3)
#   DRY_RUN   "true": nur anzeigen, nichts löschen
set -euo pipefail

REPO="${REPO:?REPO fehlt, z. B. Malte007/Little_Sister}"
KEEP="${KEEP:-3}"
DRY_RUN="${DRY_RUN:-false}"
IMAGE="$(echo "${IMAGE:-}" | tr '[:upper:]' '[:lower:]')"

# Alle Beta-Releases (keine Entwürfe), neueste zuerst
mapfile -t BETAS < <(gh api --paginate "repos/$REPO/releases?per_page=100" \
  --jq '.[] | select(.prerelease and (.draft | not)) | [.created_at, .tag_name] | @tsv' \
  | sort -r | cut -f2)

if (( ${#BETAS[@]} <= KEEP )); then
  echo "${#BETAS[@]} Beta-Release(s), höchstens $KEEP sollen bleiben – nichts zu tun."
  exit 0
fi

echo "Bleiben: ${BETAS[*]:0:KEEP}"
OLD=("${BETAS[@]:KEEP}")
echo "Werden gelöscht: ${OLD[*]}"

# Zuerst die Docker-Images (Image-Tag = Version ohne "v" und ohne Kennzeichen "-notest"). Schlägt das fehl, bleiben die Releases stehen
# und der nächste Lauf versucht beides erneut – so bleiben keine Images ohne Release zurück.
if [[ -n "$IMAGE" ]]; then
  OWNER="${IMAGE%%/*}"
  PACKAGE="${IMAGE#*/}"
  # Benutzer- oder Organisationskonto? Die Paket-API hat je eigene Pfade
  if [[ "$(gh api "users/$OWNER" --jq .type)" == "Organization" ]]; then BASE="orgs/$OWNER"; else BASE="users/$OWNER"; fi
  BASE="$BASE/packages/container/${PACKAGE//\//%2F}/versions"

  OLD_VERSIONS=("${OLD[@]#v}")
  OLD_TAGS="$(printf '%s\n' "${OLD_VERSIONS[@]%-notest}" | jq -R . | jq -sc .)"
  # Nur Image-Versionen, deren Tags ALLE zu gelöschten Betas gehören (also nie "latest" oder eine fertige Version)
  mapfile -t VERSIONS < <(gh api --paginate "$BASE?per_page=100" \
    --jq ".[] | select((.metadata.container.tags | length) > 0
                       and (.metadata.container.tags - $OLD_TAGS | length) == 0)
               | [.id, (.metadata.container.tags | join(\",\"))] | @tsv")

  for LINE in "${VERSIONS[@]+"${VERSIONS[@]}"}"; do
    ID="${LINE%%$'\t'*}"; TAGS="${LINE#*$'\t'}"
    if [[ "$DRY_RUN" == "true" ]]; then echo "[Probe] Image $IMAGE:$TAGS"; continue; fi
    gh api -X DELETE "$BASE/$ID" --silent
    echo "Image $IMAGE:$TAGS gelöscht"
  done
fi

# Releases löschen (ohne --cleanup-tag: der Git-Tag bleibt)
for TAG in "${OLD[@]}"; do
  if [[ "$DRY_RUN" == "true" ]]; then echo "[Probe] Release $TAG"; continue; fi
  gh release delete "$TAG" --repo "$REPO" --yes
  echo "Release $TAG gelöscht"
done
