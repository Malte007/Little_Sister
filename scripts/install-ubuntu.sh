#!/usr/bin/env bash
# Installiert oder aktualisiert Little Sister auf einem Ubuntu-Server als systemd-Dienst (ohne Docker).
# Aufruf als normaler Benutzer; für Systemschritte wird sudo verwendet. Zwei Wege:
#   ./scripts/install-ubuntu.sh                  aus dem Projektordner: baut aus dem Quellcode (braucht .NET SDK und Node.js)
#   ./install-ubuntu.sh --release [v0.2.0]       lädt das fertige Paket eines GitHub-Release (Standard: neuestes);
#                                                braucht nur die ASP.NET-Core-Laufzeit 10 und ffmpeg
# Fehlt etwas davon, bietet das Skript an, es zu installieren.
#
# Anpassbar per Umgebungsvariable:
#   INSTALL_DIR     Programmdateien              (Standard: /opt/little-sister)
#   DATA_DIR        Datenbank, Schlüssel         (Standard: /var/lib/little-sister)
#   RECORDINGS_DIR  Vorschlag für Aufnahmen      (Standard: /srv/little-sister/recordings)
#   GO2RTC_VERSION  go2rtc für die Live-Ansicht  (Standard: 1.9.14)
#   GO2RTC_SHA256   SHA-256 der go2rtc-Datei     (nur nötig bei anderer GO2RTC_VERSION)
#   HTTP_PORT       Port für Oberfläche und API  (nur Erstinstallation; sonst wird gefragt, Standard 8080)
#   GITHUB_REPO     Repository der Releases      (Standard: Malte007/Little_Sister)
#   GITHUB_TOKEN    nur bei privatem Repository: Token mit Lesezugriff auf Contents
set -euo pipefail

# Aufrufart: aus dem Quellcode bauen oder ein Release laden
RELEASE=""
if [[ "${1:-}" == "--release" ]]; then
  RELEASE="${2:-latest}"
elif [[ -n "${1:-}" ]]; then
  echo "Aufruf: $0 [--release [version]]" >&2
  exit 1
fi
[[ -z "$RELEASE" ]] && cd "$(dirname "$0")/.."

INSTALL_DIR="${INSTALL_DIR:-/opt/little-sister}"
DATA_DIR="${DATA_DIR:-/var/lib/little-sister}"
RECORDINGS_DIR="${RECORDINGS_DIR:-/srv/little-sister/recordings}"
GO2RTC_VERSION="${GO2RTC_VERSION:-1.9.14}"
GO2RTC_SHA256="${GO2RTC_SHA256:-}"
GITHUB_REPO="${GITHUB_REPO:-Malte007/Little_Sister}"
SERVICE_USER=littlesister
ENV_FILE=/etc/little-sister/little-sister.env

fail() { echo "Fehler: $*" >&2; exit 1; }

# Ja/Nein-Frage über das Terminal; Enter bedeutet Ja. Ohne Terminal (z. B. per Pipe) gilt Nein.
ask() {
  local answer
  ( : </dev/tty ) 2>/dev/null || return 1
  read -rp "$1 [J/n] " answer </dev/tty || return 1
  [[ -z "$answer" || "$answer" =~ ^[JjYy] ]]
}

# Lauscht schon ein Programm auf diesem TCP-Port? (ss aus iproute2, sonst Verbindungsversuch auf localhost)
port_in_use() {
  if command -v ss >/dev/null; then
    ss -Htln "sport = :$1" | grep -q .
  else
    (exec 3<>"/dev/tcp/127.0.0.1/$1") 2>/dev/null
  fi
}

# Port für Oberfläche und API: aus HTTP_PORT oder per Frage, Enter = 8080. Ohne Terminal gilt der Standard.
choose_port() {
  local port="${HTTP_PORT:-}"
  while true; do
    if [[ -z "$port" ]]; then
      if ( : </dev/tty ) 2>/dev/null; then
        read -rp "Port für Little Sister (Oberfläche und API) [8080]: " port </dev/tty || port=""
      fi
      port="${port:-8080}"
    fi
    if [[ ! "$port" =~ ^[0-9]+$ ]] || (( port < 1 || port > 65535 )); then
      [[ -n "${HTTP_PORT:-}" ]] && fail "HTTP_PORT=$HTTP_PORT ist kein gültiger Port (1–65535)"
      echo "Ungültiger Port: $port (erlaubt 1–65535)" >&2
    elif port_in_use "$port"; then
      echo "Port $port ist bereits belegt:" >&2
      command -v ss >/dev/null && { sudo ss -Htlnp "sport = :$port" >&2 || true; }
      [[ -n "${HTTP_PORT:-}" ]] && fail "Bitte einen freien Port wählen"
      ( : </dev/tty ) 2>/dev/null || fail "Port $port ist belegt; mit HTTP_PORT=<port> einen anderen wählen"
    else
      CHOSEN_PORT="$port"
      return
    fi
    port=""
  done
}

has_dotnet10() { command -v dotnet >/dev/null && dotnet --list-sdks | grep -q '^10\.'; }
has_aspnet10() { command -v dotnet >/dev/null && dotnet --list-runtimes | grep -q '^Microsoft\.AspNetCore\.App 10\.'; }
# Was für den gewählten Weg an .NET gebraucht wird: SDK zum Bauen, sonst nur die Laufzeit
if [[ -n "$RELEASE" ]]; then
  DOTNET_PACKAGE=aspnetcore-runtime-10.0
  dotnet_ok() { has_aspnet10; }
else
  DOTNET_PACKAGE=dotnet-sdk-10.0
  dotnet_ok() { has_dotnet10; }
fi

# Lädt little-sister.tar.gz eines Release nach $1 und prüft die Prüfsumme.
# Ohne Token über die öffentlichen Download-Adressen, mit Token über die GitHub-API (privates Repository).
download_release() {
  local target="$1" file
  if [[ -z "${GITHUB_TOKEN:-}" ]]; then
    local base="https://github.com/$GITHUB_REPO/releases"
    [[ "$RELEASE" == latest ]] && base+="/latest/download" || base+="/download/$RELEASE"
    for file in little-sister.tar.gz little-sister.tar.gz.sha256; do
      curl -fL --progress-bar -o "$target/$file" "$base/$file" \
        || fail "Download von $base/$file fehlgeschlagen (Repository privat? Dann GITHUB_TOKEN setzen)"
    done
  else
    local api="https://api.github.com/repos/$GITHUB_REPO/releases" release
    command -v python3 >/dev/null || fail "python3 fehlt (sudo apt install python3)"
    [[ "$RELEASE" == latest ]] && api+="/latest" || api+="/tags/$RELEASE"
    release="$(curl -fsSL -H "Authorization: Bearer $GITHUB_TOKEN" -H "Accept: application/vnd.github+json" "$api")" \
      || fail "Release $RELEASE nicht gefunden (Token gültig und mit Lesezugriff auf Contents?)"
    for file in little-sister.tar.gz little-sister.tar.gz.sha256; do
      local url
      url="$(python3 -c 'import json,sys; r=json.load(sys.stdin); print(next(a["url"] for a in r["assets"] if a["name"]==sys.argv[1]))' "$file" <<<"$release")" \
        || fail "Im Release fehlt $file"
      curl -fL --progress-bar -H "Authorization: Bearer $GITHUB_TOKEN" -H "Accept: application/octet-stream" -o "$target/$file" "$url" \
        || fail "Download von $file fehlgeschlagen"
    done
  fi
  (cd "$target" && sha256sum -c --quiet little-sister.tar.gz.sha256) || fail "Prüfsumme stimmt nicht, Download beschädigt"
}
node_ok() {
  command -v node >/dev/null &&
    node -e 'const [a,b]=process.versions.node.split(".").map(Number); process.exit(a>22||(a===22&&b>=12)?0:1)'
}

# 1) Voraussetzungen prüfen und fehlende nach Rückfrage installieren
MISSING=()
command -v curl >/dev/null || MISSING+=(curl)
command -v ffmpeg >/dev/null || MISSING+=(ffmpeg)
dotnet_ok || MISSING+=("$DOTNET_PACKAGE")
[[ -z "$RELEASE" ]] && ! node_ok && MISSING+=("nodejs (Version 24 über die Paketquelle von NodeSource)")

if (( ${#MISSING[@]} > 0 )); then
  echo "Es fehlen:"
  printf '  - %s\n' "${MISSING[@]}"
  ask "Jetzt installieren?" || fail "Bitte die fehlenden Programme installieren (siehe README) und das Skript erneut starten"

  sudo apt-get update
  APT_PACKAGES=()
  command -v curl >/dev/null || APT_PACKAGES+=(curl)
  command -v ffmpeg >/dev/null || APT_PACKAGES+=(ffmpeg)
  if ! dotnet_ok; then
    # Ältere Ubuntu-Versionen führen .NET 10 nur im Backports-PPA
    if ! apt-cache show "$DOTNET_PACKAGE" >/dev/null 2>&1; then
      ask ".NET 10 ist in den Ubuntu-Paketquellen nicht enthalten. Paketquelle ppa:dotnet/backports hinzufügen?" \
        || fail ".NET 10 fehlt"
      sudo apt-get install -y software-properties-common
      sudo add-apt-repository -y ppa:dotnet/backports
    fi
    APT_PACKAGES+=("$DOTNET_PACKAGE")
  fi
  (( ${#APT_PACKAGES[@]} > 0 )) && sudo apt-get install -y "${APT_PACKAGES[@]}"

  if [[ -z "$RELEASE" ]] && ! node_ok; then
    curl -fsSL https://deb.nodesource.com/setup_24.x | sudo -E bash -
    sudo apt-get install -y nodejs
  fi
fi

# Zur Sicherheit erneut prüfen (z. B. ein älteres Node über nvm im PATH vor /usr/bin)
dotnet_ok || fail ".NET 10 fehlt (sudo apt install $DOTNET_PACKAGE)"
command -v ffmpeg >/dev/null || fail "ffmpeg fehlt (sudo apt install ffmpeg)"
[[ -n "$RELEASE" ]] || node_ok || fail "Node.js fehlt oder ist zu alt ($(node --version 2>/dev/null || echo 'nicht gefunden')), benötigt wird mindestens 22.12"

# Port nur bei der Erstinstallation festlegen; bei Updates bleibt der eingestellte (siehe ENV_FILE)
CHOSEN_PORT=""
if [[ ! -f "$ENV_FILE" ]]; then
  choose_port
  echo "Little Sister wird auf Port $CHOSEN_PORT eingerichtet"
fi

# 2) go2rtc installieren bzw. auf die gewünschte Version bringen
if ! go2rtc -version 2>/dev/null | grep -q "$GO2RTC_VERSION"; then
  case "$(uname -m)" in aarch64|arm64) ARCH=arm64 ;; *) ARCH=amd64 ;; esac
  echo "go2rtc $GO2RTC_VERSION wird installiert"
  # Prüfsummen laut GitHub-Release; bei anderer Version per GO2RTC_SHA256 angeben
  if [[ -z "$GO2RTC_SHA256" && "$GO2RTC_VERSION" == "1.9.14" ]]; then
    case "$ARCH" in
      amd64) GO2RTC_SHA256=32d616af226bd731678ffde328b94cfb94e30339bfefc469cfb76323144615a6 ;;
      arm64) GO2RTC_SHA256=359fabade8a7a51e81a55fe6df6b0ef81764a5e1d63179577534eaaa71904b50 ;;
    esac
  fi
  GO2RTC_TMP="$(mktemp)"
  curl -fsSL -o "$GO2RTC_TMP" "https://github.com/AlexxIT/go2rtc/releases/download/v${GO2RTC_VERSION}/go2rtc_linux_${ARCH}"
  if [[ -n "$GO2RTC_SHA256" ]]; then
    echo "$GO2RTC_SHA256  $GO2RTC_TMP" | sha256sum -c --quiet - || { rm -f "$GO2RTC_TMP"; fail "Prüfsumme von go2rtc stimmt nicht"; }
  else
    echo "Warnung: keine Prüfsumme für go2rtc $GO2RTC_VERSION bekannt (GO2RTC_SHA256 setzen), Datei wird ungeprüft installiert" >&2
  fi
  sudo install -m 755 "$GO2RTC_TMP" /usr/local/bin/go2rtc
  rm -f "$GO2RTC_TMP"
fi

# 3) Paket holen: fertiges Release laden oder aus dem Quellcode bauen
WORK_DIR="$(mktemp -d)"
trap 'rm -rf "$WORK_DIR"' EXIT
if [[ -n "$RELEASE" ]]; then
  echo "Release $RELEASE wird geladen"
  download_release "$WORK_DIR"
else
  OUT="$WORK_DIR" ./scripts/package.sh
fi
tar -xzf "$WORK_DIR/little-sister.tar.gz" -C "$WORK_DIR"
PUBLISH_DIR="$WORK_DIR/little-sister"
OLD_VERSION="$(cat "$INSTALL_DIR/app/VERSION" 2>/dev/null || echo "keine")"
echo "Installiert: $OLD_VERSION, neu: $(cat "$PUBLISH_DIR/VERSION")"

# 4) Dienstbenutzer und Ordner anlegen (Daten bleiben bei Updates erhalten)
id "$SERVICE_USER" >/dev/null 2>&1 || sudo useradd --system --no-create-home --shell /usr/sbin/nologin "$SERVICE_USER"
sudo mkdir -p "$INSTALL_DIR" "$DATA_DIR" "$RECORDINGS_DIR" "$(dirname "$ENV_FILE")"
sudo chown "$SERVICE_USER:$SERVICE_USER" "$DATA_DIR" "$RECORDINGS_DIR"
# Datenbank und Schlüssel (damit ließen sich die Kamera-Passwörter entschlüsseln) nur für den Dienstbenutzer
sudo chmod 700 "$DATA_DIR"

# 5) Programmdateien austauschen
sudo systemctl stop little-sister 2>/dev/null || true
sudo rm -rf "$INSTALL_DIR/app"
sudo cp -r "$PUBLISH_DIR" "$INSTALL_DIR/app"
sudo chmod -R a+rX "$INSTALL_DIR/app"

# 6) Einstellungen nur beim ersten Mal anlegen, damit eigene Änderungen erhalten bleiben
if [[ ! -f "$ENV_FILE" ]]; then
  sudo tee "$ENV_FILE" >/dev/null <<EOF
# Einstellungen für Little Sister; nach Änderungen: sudo systemctl restart little-sister
ASPNETCORE_HTTP_PORTS=$CHOSEN_PORT
LittleSister__DataPath=$DATA_DIR
LittleSister__DefaultRecordingsPath=$RECORDINGS_DIR
EOF
fi

# 7) systemd-Dienst: startet mit dem Server und nach einem Absturz neu.
# Liegt der Aufnahmeordner auf einer eigenen Einhängung (z. B. Freigabe mit "nofail" in /etc/fstab), wartet der Dienst
# beim Start auf sie und wird beim Herunterfahren vor dem Aushängen gestoppt. Nur Reihenfolge: Fehlt sie, startet er trotzdem.
MOUNT_AFTER=""
MOUNT_POINT="$(findmnt -n -o TARGET --target "$RECORDINGS_DIR" 2>/dev/null || true)"
if [[ -n "$MOUNT_POINT" && "$MOUNT_POINT" != "/" ]]; then
  MOUNT_AFTER=" $(systemd-escape -p --suffix=mount "$MOUNT_POINT")"
  echo "Dienst wartet auf die Einhängung $MOUNT_POINT"
fi
# Intel-Grafik für die KI-Erkennung: Nur wenn eine vorhanden ist und der OpenCL-Treiber installiert ist (bzw. nach
# Rückfrage installiert wird), darf der Dienst die Grafik-Renderknoten öffnen; sonst bleiben ihm alle Geräte verborgen.
# Der Treiber aus den Ubuntu-Paketquellen ist auf älteren Ubuntu-Versionen teils zu alt für neuere Grafik (z. B. N100/N150).
# Deshalb prüft das Skript mit clinfo, ob der Treiber die Grafik wirklich erkennt, und bietet nur dann das
# Intel-Graphics-PPA (neuerer Treiber) an. Schlägt dort etwas fehl, wird das PPA wieder entfernt (Standardweg bleibt).
INTEL_PPA=kobuk-team/intel-graphics
INTEL_PPA_URL="https://ppa.launchpadcontent.net/$INTEL_PPA/ubuntu"

# Erkennt der installierte OpenCL-Treiber eine Intel-Grafik? (Gerät unter der Plattform "Intel(R) OpenCL Graphics";
# CPU-Plattformen wie PoCL zählen nicht.) Als root, damit die Renderknoten unabhängig von Gruppen lesbar sind.
opencl_sees_intel_gpu() {
  command -v clinfo >/dev/null || return 1
  sudo clinfo -l 2>/dev/null | awk '/^Platform/ { p = /Intel\(R\) OpenCL Graphics/ } p && /Device #/ { found = 1 } END { exit !found }'
}

# Ist das Intel-Graphics-PPA schon eingebunden? (alte .list- und neue .sources-Dateien)
intel_ppa_enabled() {
  grep -rqs "$INTEL_PPA_URL" /etc/apt/sources.list /etc/apt/sources.list.d/
}

# Bietet das PPA Pakete für diese Ubuntu-Version an? Nur echtes Ubuntu, nur x86_64, Release-Datei muss erreichbar sein.
intel_ppa_available() {
  local id codename
  id="$(. /etc/os-release && echo "${ID:-}")"
  codename="$(. /etc/os-release && echo "${VERSION_CODENAME:-}")"
  [[ "$id" == ubuntu && -n "$codename" && "$(uname -m)" == x86_64 ]] || return 1
  curl -fsI --max-time 15 "$INTEL_PPA_URL/dists/$codename/Release" >/dev/null 2>&1
}

# Treiber aus dem PPA installieren (apt installiert alle Pakete in einem Zug oder keins).
# Bei einem Fehler wird das PPA wieder entfernt; der Standardtreiber bleibt dann unverändert.
install_intel_ppa_driver() {
  if (sudo apt-get install -y software-properties-common \
      && sudo add-apt-repository -y "ppa:$INTEL_PPA" \
      && sudo apt-get update \
      && sudo apt-get install -y intel-opencl-icd libze-intel-gpu1 libze1); then
    return 0
  fi
  echo "Treiber aus dem Intel-PPA ließ sich nicht installieren, nutze wieder den Treiber aus den Ubuntu-Paketquellen" >&2
  sudo add-apt-repository -y --remove "ppa:$INTEL_PPA" || true
  sudo apt-get update || true
  return 1
}

DEVICES="PrivateDevices=yes"
INTEL_GPU=""
for node in /sys/class/drm/renderD*; do
  [[ -e "$node" ]] || continue
  driver="$(basename "$(readlink -f "$node/device/driver")")"
  [[ "$driver" == i915 || "$driver" == xe ]] && INTEL_GPU=yes
done
if [[ -n "$INTEL_GPU" ]]; then
  if ! dpkg -s intel-opencl-icd >/dev/null 2>&1 \
    && ask "Intel-Grafik gefunden. Für die KI-Erkennung nutzen? (installiert intel-opencl-icd, ca. 250 MB)"; then
    # Erst der Standardweg aus den Ubuntu-Paketquellen; clinfo (klein) dient nur der Prüfung
    sudo apt-get update || true
    sudo apt-get install -y intel-opencl-icd clinfo || echo "Grafiktreiber konnte nicht installiert werden" >&2
  fi
  if dpkg -s intel-opencl-icd >/dev/null 2>&1; then
    command -v clinfo >/dev/null || sudo apt-get install -y clinfo || true
    if opencl_sees_intel_gpu; then
      echo "Grafiktreiber erkennt die Intel-Grafik"
    elif ! command -v clinfo >/dev/null; then
      echo "Hinweis: clinfo fehlt, Grafiktreiber nicht geprüft. Ob die Grafik genutzt wird, zeigt die KI-Seite."
    elif intel_ppa_enabled; then
      echo "Hinweis: Auch der Treiber aus dem Intel-PPA erkennt die Grafik nicht. Die KI läuft dann auf der CPU."
    elif ! intel_ppa_available; then
      echo "Hinweis: Der Grafiktreiber erkennt die Intel-Grafik nicht, und für diese Ubuntu-Version gibt es keinen"
      echo "         neueren Treiber im Intel-PPA (oder es ist nicht erreichbar). Die KI läuft dann auf der CPU."
    elif ask "Der Grafiktreiber aus den Ubuntu-Paketquellen erkennt diese Intel-Grafik nicht (oft bei neueren Prozessoren).
Neueren Treiber aus dem Intel-Graphics-PPA (ppa:$INTEL_PPA) installieren? Bei Nein läuft die KI auf der CPU."; then
      if install_intel_ppa_driver && opencl_sees_intel_gpu; then
        echo "Treiber aus dem Intel-PPA erkennt die Intel-Grafik"
      else
        echo "Hinweis: Die Grafik wird weiterhin nicht erkannt. Die KI läuft dann auf der CPU."
      fi
    fi
    DEVICES="PrivateDevices=no
DevicePolicy=closed
DeviceAllow=char-drm rw"
    getent group render >/dev/null && DEVICES+="
SupplementaryGroups=render"
    echo "KI-Erkennung darf die Intel-Grafik nutzen"
  fi
fi

sudo tee /etc/systemd/system/little-sister.service >/dev/null <<EOF
[Unit]
Description=Little Sister (Kameras, Aufnahme, Live-Ansicht)
# Erst nach dem Einhängen von Platten und Freigaben starten (fehlt eine, startet der Dienst trotzdem)
After=network-online.target local-fs.target remote-fs.target$MOUNT_AFTER
Wants=network-online.target

[Service]
User=$SERVICE_USER
WorkingDirectory=$INSTALL_DIR/app
EnvironmentFile=$ENV_FILE
ExecStart=/usr/bin/dotnet $INSTALL_DIR/app/LittleSister.Api.dll
Restart=always
RestartSec=5
# ffmpeg mit "q" beenden lassen, damit das letzte Segment vollständig geschrieben wird
TimeoutStopSec=30

# Härtung: keine neuen Rechte, System nur lesbar, kein Zugriff auf Home-Ordner, Kernel und fremde Prozesse.
# ProtectSystem=full statt strict, damit der Aufnahmeordner später in der Oberfläche frei geändert werden kann
# (/srv, /mnt, /media, /var bleiben beschreibbar, soweit die Dateirechte es erlauben).
# MemoryDenyWriteExecute fehlt bewusst: verträgt sich nicht mit dem JIT von .NET.
# Geräte: keine, außer der Intel-Grafik für die KI-Erkennung (DevicePolicy=closed erlaubt nur /dev/null usw. und die Renderknoten).
NoNewPrivileges=yes
CapabilityBoundingSet=
AmbientCapabilities=
ProtectSystem=full
ProtectHome=yes
PrivateTmp=yes
$DEVICES
ProtectProc=invisible
ProtectClock=yes
ProtectHostname=yes
ProtectKernelTunables=yes
ProtectKernelModules=yes
ProtectKernelLogs=yes
ProtectControlGroups=yes
RestrictAddressFamilies=AF_INET AF_INET6 AF_UNIX AF_NETLINK
RestrictNamespaces=yes
RestrictRealtime=yes
RestrictSUIDSGID=yes
LockPersonality=yes
SystemCallArchitectures=native
SystemCallFilter=@system-service
SystemCallErrorNumber=EPERM

[Install]
WantedBy=multi-user.target
EOF

sudo systemctl daemon-reload
sudo systemctl enable --now little-sister
sudo systemctl restart little-sister

PORT="$(sudo grep -oP '^ASPNETCORE_HTTP_PORTS=\K\d+' "$ENV_FILE" || echo 8080)"
echo
echo "Little Sister läuft: http://$(hostname -I | awk '{print $1}'):$PORT"
echo "Protokoll ansehen:   journalctl -u little-sister -f"
