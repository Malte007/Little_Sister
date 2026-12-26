#!/usr/bin/env bash
# Baut Backend und Weboberfläche und führt alle Tests aus.
# Wird lokal und von GitHub/Gitea Actions gleichermaßen aufgerufen.
#   SKIP_TESTS  "true": nur bauen, Tests überspringen (CI bei Tags mit Kennzeichen "-notest")
set -euo pipefail
cd "$(dirname "$0")/.."

echo "::group::Weboberfläche"
pushd web >/dev/null
npm ci
npm run lint
npm run check
if [[ "${SKIP_TESTS:-false}" != "true" ]]; then npm test; fi
npm run build
popd >/dev/null
echo "::endgroup::"

echo "::group::Backend"
dotnet restore LittleSister.slnx
dotnet build LittleSister.slnx --configuration Release --no-restore
if [[ "${SKIP_TESTS:-false}" == "true" ]]; then
  echo "Tests übersprungen (SKIP_TESTS=true)"
else
  dotnet test LittleSister.slnx --configuration Release --no-build \
    --logger "trx" --results-directory artifacts/test-results
fi
echo "::endgroup::"
