#!/usr/bin/env bash
# Holt die offiziellen OpenVINO-Laufzeitbibliotheken (Apache 2.0) für die KI-Erkennung.
# Quelle ist das Linux-Paket von PyPI; daraus werden nur die nötigen .so-Dateien übernommen
# (C-Schnittstelle, CPU- und Intel-Grafik-Plugin, ONNX-Leser, TBB, hwloc) samt Lizenztexten.
# Aufruf: scripts/fetch-openvino.sh <Zielordner>   (Ergebnis: <Zielordner>/libopenvino_c.so.* …)
set -euo pipefail

TARGET="${1:?Zielordner fehlt, z. B. publish/openvino}"
# Version hier und in THIRD-PARTY-NOTICES gemeinsam anheben
OPENVINO_VERSION="2026.5.1"
WHEEL="openvino-2026.5.1-23908-cp312-cp312-manylinux_2_28_x86_64.whl"
URL="https://files.pythonhosted.org/packages/f3/ff/3a5d14755dd0ff549544f1119981d47d4bf1f26a7dac54f79be0b1c4a283/$WHEEL"
SHA256="e5861b1d6cc8ad199fe47700a5fe30b181d33363c8ad01663ee76f414b558d00"

if [[ "$(uname -m)" != "x86_64" ]]; then
  echo "OpenVINO wird nur für x86_64 mitgeliefert; KI-Erkennung bleibt auf $(uname -m) aus." >&2
  exit 0
fi

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

echo "OpenVINO $OPENVINO_VERSION wird geladen"
curl -fsSL --retry 3 -o "$TMP/$WHEEL" "$URL"
echo "$SHA256  $TMP/$WHEEL" | sha256sum -c --quiet -

# Nur diese Dateien werden gebraucht (Rest: Python, andere Frontends, NPU)
FILES=(
  libopenvino.so.2651 libopenvino_c.so.2651
  libopenvino_intel_cpu_plugin.so libopenvino_intel_gpu_plugin.so
  libopenvino_onnx_frontend.so.2651
  libtbb.so.12 libtbbmalloc.so.2 libtbbbind_2_5.so.3 libhwloc.so.15
)
mkdir -p "$TMP/x"
if command -v unzip >/dev/null; then
  unzip -q "$TMP/$WHEEL" 'openvino/libs/*' 'openvino-*.dist-info/*' -d "$TMP/x"
else
  python3 -c 'import sys, zipfile; z = zipfile.ZipFile(sys.argv[1]); z.extractall(sys.argv[2], [n for n in z.namelist() if n.startswith("openvino/libs/") or ".dist-info/" in n])' "$TMP/$WHEEL" "$TMP/x"
fi

mkdir -p "$TARGET/licenses"
for f in "${FILES[@]}"; do
  install -m 644 "$TMP/x/openvino/libs/$f" "$TARGET/$f"
done
# Lizenztexte von OpenVINO und den mitgelieferten Bibliotheken (TBB, hwloc …)
find "$TMP"/x/openvino-*.dist-info -type f \( -iname '*licen*' -o -iname '*notice*' -o -path '*licenses*' \) -exec cp {} "$TARGET/licenses/" \;
echo "OpenVINO-Bibliotheken in $TARGET"
