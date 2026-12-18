#!/usr/bin/env bash
# Entfernt eine mit install-ubuntu.sh eingerichtete Installation von Little Sister (systemd-Dienst ohne Docker).
# Aufruf als normaler Benutzer mit sudo-Recht:
#   bash uninstall-ubuntu.sh                       (liegt auch unter /opt/little-sister/app/uninstall-ubuntu.sh)
#
# Entfernt ohne weitere Rückfrage (nach einer Bestätigung zu Beginn):
#   Dienst little-sister, Programm in INSTALL_DIR, Einstellungen in /etc/little-sister, Dienstbenutzer littlesister
# Nur nach ausdrücklicher Rückfrage:
#   go2rtc, Datenbank/Schlüssel in DATA_DIR, Aufnahmen (dafür muss "löschen" eingetippt werden)
# Nie entfernt: mitinstallierte Pakete (.NET, ffmpeg, Node.js) und Paketquellen; am Ende steht, wie das geht.
# Braucht ein Terminal für die Rückfragen; ohne (z. B. per Pipe) bricht es ab, ohne etwas zu ändern.
#
# Anpassbar per Umgebungsvariable (nur nötig, wenn bei der Installation geändert):
#   INSTALL_DIR     Programmdateien  (Standard: /opt/little-sister)
#   DATA_DIR        Datenbank        (Standard: aus der Einstellungsdatei, sonst /var/lib/little-sister)
set -euo pipefail

INSTALL_DIR="${INSTALL_DIR:-/opt/little-sister}"
SERVICE_USER=littlesister
SERVICE_NAME=little-sister
UNIT_FILE=/etc/systemd/system/$SERVICE_NAME.service
ENV_FILE=/etc/little-sister/little-sister.env
GO2RTC_BIN=/usr/local/bin/go2rtc
MARKER_FILE=.little-sister

# Das Skript kann aus INSTALL_DIR heraus laufen, das gleich gelöscht wird
cd /

fail() { echo "Fehler: $*" >&2; exit 1; }
has_tty() { ( : </dev/tty ) 2>/dev/null; }

# Ja/Nein-Frage, Enter bedeutet Ja. Ohne Terminal gilt Nein.
ask() {
  local answer
  has_tty || return 1
  read -rp "$1 [J/n] " answer </dev/tty || return 1
  [[ -z "$answer" || "$answer" =~ ^[JjYy] ]]
}

# Ja/Nein-Frage, Enter bedeutet Nein (für alles, was Daten löscht)
ask_no() {
  local answer
  has_tty || return 1
  read -rp "$1 [j/N] " answer </dev/tty || return 1
  [[ "$answer" =~ ^[JjYy] ]]
}

# Löschen nur, wenn das Wort "löschen" eingetippt wird (für Aufnahmen)
ask_word() {
  local answer
  has_tty || return 1
  read -rp "$1 Zum Löschen \"löschen\" eintippen, Enter = behalten: " answer </dev/tty || return 1
  [[ "$answer" == "löschen" || "$answer" == "loeschen" ]]
}

# Wert aus der Einstellungsdatei lesen (gehört root, daher sudo)
env_value() { sudo grep -oP "^$1=\K.*" "$ENV_FILE" 2>/dev/null | tail -n 1 || true; }

# Einhängepunkt, auf dem ein Ordner liegt (leer bei der Systemplatte /)
mount_of() {
  local target
  target="$(findmnt -n -o TARGET --target "$1" 2>/dev/null || true)"
  [[ "$target" == "/" ]] && target=""
  echo "$target"
}

command -v sudo >/dev/null || fail "sudo fehlt"
command -v systemctl >/dev/null || fail "systemd fehlt; dieses Skript ist nur für Installationen mit install-ubuntu.sh"

# 1) Einstellungen lesen, solange sie noch da sind
DATA_DIR="${DATA_DIR:-$(env_value LittleSister__DataPath)}"
DATA_DIR="${DATA_DIR:-/var/lib/little-sister}"
PORT="$(env_value ASPNETCORE_HTTP_PORTS)"
PORT="${PORT:-8080}"

# Aufnahmeordner: der eingestellte und alle früheren (aus der Datenbank) sowie der Vorschlag der Installation.
# Die Datenbank wird nur lesend geöffnet; ohne python3 bleibt es beim Vorschlag aus der Einstellungsdatei.
RECORDING_ROOTS=()
DB_FILE="$DATA_DIR/littlesister.db"
READ_ROOTS='
import sqlite3, sys
db = sqlite3.connect(f"file:{sys.argv[1]}?mode=ro", uri=True)
roots = [r[0] for r in db.execute("SELECT RecordingsPath FROM SystemSettings")]
roots += [r[0] for r in db.execute("SELECT DISTINCT StorageRoot FROM Segments")]
print("\n".join(dict.fromkeys(r for r in roots if r)))
'
if sudo test -f "$DB_FILE" && command -v python3 >/dev/null; then
  while IFS= read -r root; do
    [[ -n "$root" ]] && RECORDING_ROOTS+=("$root")
  done < <(sudo python3 -I -c "$READ_ROOTS" "$DB_FILE" 2>/dev/null || true)
fi
DEFAULT_ROOT="$(env_value LittleSister__DefaultRecordingsPath)"
[[ -n "$DEFAULT_ROOT" ]] && RECORDING_ROOTS+=("$DEFAULT_ROOT")
# Doppelte entfernen, nur vorhandene Ordner behalten
declare -A SEEN=()
ROOTS=()
for root in "${RECORDING_ROOTS[@]}"; do
  root="${root%/}"
  [[ -z "$root" || -n "${SEEN[$root]:-}" ]] && continue
  SEEN[$root]=1
  sudo test -d "$root" && ROOTS+=("$root")
done

# Ist überhaupt etwas installiert?
if [[ ! -f "$UNIT_FILE" && ! -d "$INSTALL_DIR" && ! -f "$ENV_FILE" ]] && ! id "$SERVICE_USER" >/dev/null 2>&1; then
  echo "Little Sister ist nicht installiert (kein Dienst, kein $INSTALL_DIR, kein $ENV_FILE, kein Benutzer $SERVICE_USER)."
  exit 0
fi

# 2) Übersicht und Bestätigung
echo "Little Sister $(cat "$INSTALL_DIR/app/VERSION" 2>/dev/null || echo "(Version unbekannt)") wird deinstalliert."
echo
echo "Wird entfernt:"
echo "  - Dienst $SERVICE_NAME ($UNIT_FILE)"
echo "  - Programm $INSTALL_DIR"
echo "  - Einstellungen $(dirname "$ENV_FILE")"
echo "  - Dienstbenutzer $SERVICE_USER"
echo "Wird gefragt:"
[[ -x "$GO2RTC_BIN" ]] && echo "  - go2rtc ($GO2RTC_BIN)"
sudo test -d "$DATA_DIR" && echo "  - Datenbank, Schlüssel, Sicherungen, KI-Modelle ($DATA_DIR)"
for root in "${ROOTS[@]}"; do echo "  - Aufnahmen ($root)"; done
echo
ask "Fortfahren?" || { echo "Abgebrochen, nichts geändert."; exit 1; }

# 3) Dienst stoppen und entfernen (ffmpeg und go2rtc sind Kindprozesse und enden mit)
sudo systemctl disable --now "$SERVICE_NAME" 2>/dev/null || true
sudo rm -f "$UNIT_FILE"
sudo systemctl daemon-reload
sudo systemctl reset-failed "$SERVICE_NAME" 2>/dev/null || true
echo "Dienst entfernt"

# 4) Programm und Einstellungen
sudo rm -rf "$INSTALL_DIR"
sudo rm -rf "$(dirname "$ENV_FILE")"
echo "Programm und Einstellungen entfernt"

# 5) go2rtc: wurde von install-ubuntu.sh nach /usr/local/bin gelegt; könnte aber auch von anderen Programmen genutzt werden
if [[ -x "$GO2RTC_BIN" ]]; then
  if ask "go2rtc ($GO2RTC_BIN) entfernen? Nur verneinen, wenn ein anderes Programm es nutzt."; then
    sudo rm -f "$GO2RTC_BIN"
    echo "go2rtc entfernt"
  else
    echo "go2rtc bleibt"
  fi
fi

# 6) Datenbank und Schlüssel (Kameras, Benutzer, Einstellungen, Ereignisse). Ohne sie lassen sich Aufnahmen
# nach einer Neuinstallation zwar wieder einlesen, Kameras und Benutzer müssen aber neu angelegt werden.
KEPT_DATA=()
if sudo test -d "$DATA_DIR"; then
  if ask_no "Datenbank, Schlüssel und Sicherungen in $DATA_DIR löschen? Kameras, Benutzer und Einstellungen gehen verloren."; then
    sudo rm -rf "$DATA_DIR"
    echo "$DATA_DIR gelöscht"
  else
    KEPT_DATA+=("$DATA_DIR")
    echo "$DATA_DIR bleibt"
  fi
fi

# 7) Aufnahmen: nur nach eingetipptem "löschen". Liegt der Ordner auf einer Einhängung (Netzfreigabe, virtiofs,
# eigene Platte), wird nur der Inhalt gelöscht, nie der Einhängepunkt selbst.
for root in "${ROOTS[@]}"; do
  mount="$(mount_of "$root")"
  echo
  echo "Aufnahmeordner: $root"
  [[ -n "$mount" ]] && echo "  liegt auf der Einhängung $mount ($(findmnt -n -o FSTYPE --target "$root" 2>/dev/null || echo "?")), z. B. einer Freigabe"
  sudo test -f "$root/$MARKER_FILE" || echo "  Achtung: keine Kennungsdatei $MARKER_FILE, vielleicht nicht der richtige Ordner oder die Freigabe ist nicht eingehängt"
  if ask_word "Alle Aufnahmen in $root unwiderruflich löschen?"; then
    sudo find "$root" -mindepth 1 -delete || echo "Warnung: nicht alles in $root ließ sich löschen" >&2
    # Den Ordner selbst nur entfernen, wenn er kein Einhängepunkt ist
    [[ "$mount" != "$root" ]] && sudo rmdir "$root" 2>/dev/null || true
    echo "Aufnahmen in $root gelöscht"
  else
    KEPT_DATA+=("$root")
    echo "$root bleibt; eine Neuinstallation mit diesem Aufnahmeordner liest die Aufnahmen wieder ein"
  fi
done
# Leeren Elternordner der Standardinstallation aufräumen
sudo rmdir /srv/little-sister 2>/dev/null || true

# 8) Dienstbenutzer zuletzt, damit oben noch alles mit seinen Rechten erreichbar war
if id "$SERVICE_USER" >/dev/null 2>&1; then
  SERVICE_UID="$(id -u "$SERVICE_USER")"
  sudo userdel "$SERVICE_USER"
  # Eigene Gruppe entfernt userdel normalerweise mit; falls nicht, hier
  getent group "$SERVICE_USER" >/dev/null && sudo groupdel "$SERVICE_USER" 2>/dev/null || true
  echo "Benutzer $SERVICE_USER entfernt"
fi

# 9) Hinweise
echo
echo "Little Sister ist deinstalliert."
if (( ${#KEPT_DATA[@]} > 0 )); then
  echo
  echo "Erhalten geblieben (gehören jetzt der Benutzernummer ${SERVICE_UID:-?} ohne Namen):"
  printf '  %s\n' "${KEPT_DATA[@]}"
  echo "Nach einer Neuinstallation (neuer Benutzer, evtl. andere Nummer) die Ordner wieder zuweisen:"
  echo "  sudo chown -R $SERVICE_USER: <ordner>  und dann  sudo systemctl restart $SERVICE_NAME"
fi
echo
echo "Nicht entfernt wurden mitinstallierte Pakete, falls install-ubuntu.sh sie eingerichtet hat. Bei Bedarf selbst entfernen:"
echo "  sudo apt remove aspnetcore-runtime-10.0 dotnet-sdk-10.0 ffmpeg nodejs"
echo "  (Paketquellen: ppa:dotnet/backports, /etc/apt/sources.list.d/nodesource.*)"
if command -v ufw >/dev/null && sudo ufw status 2>/dev/null | grep -q '^Status: active'; then
  echo "Firewall-Freigaben, falls angelegt:  sudo ufw delete allow $PORT/tcp  und  sudo ufw delete allow 8555"
fi
echo "Das Protokoll im Journal bleibt bis zur normalen Rotation erhalten (journalctl -u $SERVICE_NAME)."
