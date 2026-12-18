# Little Sister

Selbst gehosteter Dienst für Überwachungskameras: Kameras verwalten, live ansehen, Aufnahmen in einem Ringspeicher ablegen und über eine Zeitleiste mit Bewegungsmarkern abspielen.

| Live-Ansicht | Aufnahmen mit Zeitleiste |
| --- | --- |
| ![Live-Ansicht mit vier Kameras](docs/screenshots/live.png) | ![Synchrone Wiedergabe zweier Kameras mit Zeitleiste und Bewegungsmarkern](docs/screenshots/aufnahmen.png) |
| **Kameras** | **Bewegungserkennung mit Erkennungsbereichen** |
| ![Kameraliste mit Status und Speicher](docs/screenshots/kameras.png) | ![Kamera bearbeiten: Aufnahme bei Bewegung, Erkennungsbereiche](docs/screenshots/bewegung.png) |

<sub>Screenshots mit gezeichneten Demo-Testbildern.</sub>

## Funktionen

- **Kameras** per ONVIF-Suche oder RTSP-Adresse hinzufügen; Zugangsdaten verschlüsselt gespeichert; Konfiguration als JSON exportieren und importieren.
- **Live-Ansicht** über go2rtc (WebRTC, MSE als Rückfall): Kachelraster mit Substream, Einzelansicht mit voller Auflösung, Ton, Drehung und Vollbild. Kamerastatus live per SignalR.
- **Aufnahme** dauerhaft oder **bei Bewegung** (eigene Bilderkennung oder ONVIF-Ereignisse, Vor- und Nachlauf, Erkennungsbereiche). Ein ffmpeg-Prozess je Kamera, Segmente ohne Umwandlung, Neustart bei Ausfall.
- **KI-Erkennung** (optional, ab Werk aus): Aufnahme nur, wenn Personen, Fahrzeuge oder Tiere im Bild sind. Läuft lokal auf dem Server (OpenVINO, Intel-Grafik oder CPU), keine Cloud.
- **Ringspeicher** mit Kontingent je Kamera, maximaler Aufbewahrung und globaler Freispeichergrenze.
- **Wiedergabe**: Zeitleiste je Tag mit Vorschaubildern und Bewegungsmarkern, 1×–8×, bis zu neun Kameras synchron, Export eines Zeitraums als MP4.
- **Benutzer** mit Rollen Admin/Betrachter, Login per Cookie (Web) oder Token (Apps).

Technik: ASP.NET Core (.NET 10) mit EF Core und SQLite, SvelteKit + TypeScript als statische Single-Page-App, go2rtc und ffmpeg als eigene Prozesse. Betrieb als systemd-Dienst auf einem Ubuntu-Server oder als Docker-Container (z. B. Unraid).

## Installation

Es gibt zwei Wege. Bei beiden öffnet man danach `http://<server>:8080` und richtet im Assistenten Admin-Konto, Aufnahmeordner, Sprache und Zeitzone ein.

| Weg | Geeignet für |
| --- | --- |
| [Ubuntu-Server](#ubuntu-server) | eigener Server oder VM; Little Sister läuft als systemd-Dienst |
| [Docker auf Unraid](#docker-auf-unraid) | Unraid oder ein anderer Docker-Host; fertiges Image `ghcr.io/malte007/little_sister` |

### Ubuntu-Server

**1. Installieren** (auf dem Server, als normaler Benutzer mit sudo-Recht):

```fish
curl -fsSLO https://github.com/Malte007/Little_Sister/releases/latest/download/install-ubuntu.sh
bash install-ubuntu.sh --release
```

| Zeile | Wirkung |
| --- | --- |
| `curl -fsSLO …` | lädt das Installationsskript des neuesten Release |
| `bash install-ubuntu.sh --release` | installiert fehlende Pakete (ASP.NET-Core-Laufzeit, ffmpeg) nach Rückfrage, lädt Little Sister samt go2rtc, richtet den Dienst ein und startet ihn |

Das Skript fragt einmal nach dem Port (Enter = 8080).

**2. Einrichten:** `http://<server>:8080` im Browser öffnen und den Assistenten durchklicken. Den vorgeschlagenen Aufnahmeordner `/srv/little-sister/recordings` übernehmen. Ein anderer Ordner muss dem Benutzer `littlesister` gehören (`sudo chown -R littlesister: <ordner>`); liegt er auf einer Netzfreigabe oder eigenen Platte, [diesen Abschnitt](#aufnahmeordner-auf-netzfreigabe-oder-eigener-platte) lesen.

**3. Firewall** (nur wenn ufw aktiv ist): `sudo ufw allow 8080/tcp` und `sudo ufw allow 8555` (WebRTC für die Live-Ansicht).

**Aktualisieren:** dieselben zwei Zeilen wie in Schritt 1 erneut ausführen. Datenbank, Aufnahmen und Einstellungen bleiben erhalten; die Datenbank wird vor Änderungen automatisch gesichert.

| Was | Wo |
| --- | --- |
| Programm | `/opt/little-sister/app` |
| Datenbank, Schlüssel, Sicherungen, KI-Modelle | `/var/lib/little-sister` |
| Einstellungen | `/etc/little-sister/little-sister.env` |
| Protokoll | `journalctl -u little-sister -f` |

Der Dienst läuft mit systemd-Härtung: eigener Benutzer ohne Sonderrechte, Systemordner nur lesbar, kein Zugriff auf `/home`, eigenes `/tmp`, keine Geräte außer ggf. der Intel-Grafik für die KI-Erkennung. Ein Aufnahmeordner unter `/home` funktioniert deshalb nicht; `/srv`, `/mnt`, `/media` und `/var` gehen. Der Datenordner ist nur für den Dienstbenutzer lesbar. Wie streng der Dienst abgeschottet ist, zeigt `systemd-analyze security little-sister`.

<details>
<summary>Sonderfälle: privates Repository, bestimmte Version, aus dem Quellcode bauen</summary>

- **Privates Repository:** GitHub verlangt dann für den Download eine Anmeldung. Ein Fine-grained-Token mit Lesezugriff auf **Contents** anlegen und so installieren:

  ```fish
  set -x GITHUB_TOKEN github_pat_…
  curl -fsSL -H "Authorization: Bearer $GITHUB_TOKEN" -H "Accept: application/vnd.github.raw" -o install-ubuntu.sh https://api.github.com/repos/Malte007/Little_Sister/contents/scripts/install-ubuntu.sh
  bash install-ubuntu.sh --release
  ```

  | Zeile | Wirkung |
  | --- | --- |
  | `set -x GITHUB_TOKEN …` | merkt sich das Token für diese Terminal-Sitzung; das Skript lädt damit das Paket |
  | `curl … contents/scripts/install-ubuntu.sh` | lädt das Skript über die GitHub-API |
  | `bash install-ubuntu.sh --release` | installiert wie oben |

- **Bestimmte Version:** `bash install-ubuntu.sh --release v0.9.0`.
- **Aus dem Quellcode** (Entwicklungsstand ohne Release, braucht .NET 10 SDK, Node.js 24 und git): Repository klonen und darin `./scripts/install-ubuntu.sh` ohne `--release` ausführen.

</details>

**Deinstallieren:**

```fish
bash /opt/little-sister/app/uninstall-ubuntu.sh
```

| Zeile | Wirkung |
| --- | --- |
| `bash …/uninstall-ubuntu.sh` | stoppt und entfernt den Dienst, löscht Programm, Einstellungen und den Benutzer `littlesister`; fragt einzeln nach go2rtc, Datenbank und Aufnahmen |

Das Skript liegt ab der nächsten Version im Programmordner; bei älteren Installationen vorher wie das Installationsskript laden (`curl -fsSLO https://github.com/Malte007/Little_Sister/releases/latest/download/uninstall-ubuntu.sh`, privates Repository: Pfad `contents/scripts/uninstall-ubuntu.sh` wie oben). Datenbank und Aufnahmen bleiben, wenn man bei den Fragen Enter drückt; Aufnahmen werden nur gelöscht, wenn man `löschen` eintippt. Liegt der Aufnahmeordner auf einer Freigabe oder eigenen Platte, wird nur sein Inhalt gelöscht, nie der Einhängepunkt. Mitinstallierte Pakete (.NET, ffmpeg, Node.js) bleiben; der Befehl zum Entfernen steht am Ende der Ausgabe.

### Docker auf Unraid

Das Image wird bei jedem Versions-Tag von GitHub gebaut: `ghcr.io/malte007/little_sister:latest` (neueste Version) bzw. `…:1.0.3` (genau diese Version). Die Versionsnummer im Image steht **ohne „v“**: Tag `v1.1.0-beta.1` → `ghcr.io/malte007/little_sister:1.1.0-beta.1`. Vorabversionen (Tag auf einem Commit, der noch nicht auf `main` liegt, z. B. aus `develop`) gibt es nur unter ihrer Versionsnummer; `latest` bleibt dann unverändert. Das Image enthält OpenVINO und den Intel-OpenCL-Treiber für die KI-Erkennung (rund 380 MB mehr als ohne KI).

**1. Ordner vorbereiten (wichtig!).** Der Container läuft als `nobody:users` (Benutzer 99, Gruppe 100) und darf nur in Ordner schreiben, die diesem Benutzer gehören. Legt Unraid einen fehlenden Ordner erst beim Start des Containers an, gehört er `root`; dann schlägt die Einrichtung fehl und es gibt keine Aufnahmen. Deshalb **vor dem ersten Start**:

1. **Aufnahmen:** Unter **Shares → Share hinzufügen** (Add Share) einen Share anlegen, z. B. `aufnahmen`, bei **Primärer Speicher** das Array bzw. den Pool für die Aufnahmen wählen und keinen Cache mit Mover verwenden (sonst verschiebt der Mover die Aufnahmen ständig). Neue Shares gehören automatisch `nobody:users`.
2. **Daten:** Ordner `little-sister` im Share `appdata` mit dem Datei-Manager anlegen und `nobody` übergeben. Der Datei-Manager ist das Ordnersymbol oben rechts (sonst unter **Apps** das Plugin *Dynamix File Manager* installieren): `appdata` öffnen → **Neuer Ordner** `little-sister` → beim neuen Ordner **Besitzer ändern** auf Benutzer `nobody`, Gruppe `users` → **Rechte ändern**: Besitzer und Gruppe Lesen/Schreiben, andere keine.

Lief der Container schon einmal ohne diese Schritte, den Ordner `appdata/little-sister` genauso auf `nobody:users` umstellen (im Datei-Manager mit Unterordnern) und den Container neu starten.

**2. Container anlegen.** In Unraid **Docker → Container hinzufügen** (Add Container), Vorlage leer lassen, oben rechts **Erweiterte Ansicht** einschalten und eintragen:

| Feld | Wert |
| --- | --- |
| Name | `little-sister` |
| Repository | `ghcr.io/malte007/little_sister:latest` |
| Netzwerktyp | `Host` |
| WebUI | `http://[IP]:8080/` |
| Zusätzliche Parameter (Extra Parameters) | `--user 99:100 --security-opt no-new-privileges --cap-drop ALL` |

Dann über **Weiteren Pfad, Port, Variable … hinzufügen** (Add another Path, Port, Variable…) zwei Pfade und eine Variable anlegen:

| Typ | Container-Pfad / Schlüssel | Wert auf Unraid |
| --- | --- | --- |
| Pfad | `/data` | `/mnt/user/appdata/little-sister` |
| Pfad | `/recordings` | der Aufnahme-Share aus Schritt 1, z. B. `/mnt/user/aufnahmen` |
| Variable | `TZ` | `Europe/Berlin` |

Warum so:

- **Host-Netzwerk**, damit die ONVIF-Kamerasuche (Multicast) und WebRTC ohne weitere Einstellungen funktionieren. Little Sister belegt damit direkt die Ports **8080** (Oberfläche), **8555 TCP/UDP** (WebRTC) und **1984** (go2rtc, nur intern).
- **`--user 99:100`** lässt den Container als Unraid-Standardbenutzer `nobody:users` laufen, dem auch die Shares gehören. Beide Ordner müssen deshalb `nobody:users` gehören (Schritt 1).
- **`--security-opt no-new-privileges --cap-drop ALL`** härtet den Container: Little Sister braucht weder root noch Linux-Capabilities, und kein Programm im Container kann sich per setuid mehr Rechte holen.

**Optional: Intel-Grafik für die KI-Erkennung.** Nur nötig, wenn die KI die Intel-Grafik (iGPU) nutzen soll; ohne diesen Schritt rechnet sie auf der CPU.

1. Im Container (Bearbeiten, **Erweiterte Ansicht**) über **Weiteren Pfad, Port, Variable, Label oder Gerät hinzufügen** einen Eintrag anlegen: **Konfigurationstyp** `Gerät` (Device), **Wert** `/dev/dri`. **Anwenden**.
2. In Little Sister **Einstellungen → KI-Erkennung** öffnen. Unter **Hardware** steht jetzt „Grafik (GPU)“ mit Gerätename (z. B. Intel UHD Graphics 730). Fertig.
3. Steht dort stattdessen der gelbe Hinweis „Little Sister darf die Grafik … nicht öffnen … `--group-add 18` ergänzen“: genau diesen Text mit der dort genannten Zahl im Container im Feld **Zusätzliche Parameter** (Extra Parameters) hinten anhängen, z. B. `--user 99:100 --security-opt no-new-privileges --cap-drop ALL --group-add 18`, und **Anwenden**. Grund: Der Container läuft als `nobody` und darf das Gerät sonst nicht öffnen; die Gruppe gibt ihm genau dieses Recht, mehr nicht. Auf vielen Unraid-Servern darf jeder auf die Grafik zugreifen, dann erscheint der Hinweis nicht.

**3. Starten und einrichten.** **Anwenden** (Apply) klicken; Unraid lädt das Image und startet den Container. Danach im Docker-Reiter beim Container **WebUI** öffnen (oder `http://<unraid-ip>:8080`) und den Assistenten durchklicken. Als Aufnahmeordner `/recordings` stehen lassen.

**4. Aktualisieren.** Nach einer neuen Version auf Unraid **Docker → Nach Updates suchen** (Check for Updates) und beim Container **Update anwenden**. Datenbank-Migrationen laufen beim Start, vorher wird die Datenbank nach `/data/backups` gesichert.

Andere Docker-Hosts: Die `docker-compose.yml` im Repository enthält dieselben Einstellungen; im Ordner mit der Datei `docker compose up -d` ausführen.

### Port nachträglich ändern

Standard ist **8080**. Belegt schon ein anderes Programm den Port, oder soll Little Sister unter einem anderen Port laufen:

**Ubuntu-Server**

```fish
sudo sed -i 's/^ASPNETCORE_HTTP_PORTS=.*/ASPNETCORE_HTTP_PORTS=9000/' /etc/little-sister/little-sister.env
sudo systemctl restart little-sister
sudo ufw allow 9000/tcp
```

| Zeile | Wirkung |
| --- | --- |
| `sudo sed -i …` | setzt in der Einstellungsdatei den Port auf 9000 (Zahl nach Wunsch ändern); alternativ die Datei mit `sudo nano /etc/little-sister/little-sister.env` von Hand bearbeiten |
| `sudo systemctl restart little-sister` | startet den Dienst mit dem neuen Port neu |
| `sudo ufw allow 9000/tcp` | gibt den neuen Port in der Firewall frei (nur nötig, wenn ufw aktiv ist) |

Danach ist Little Sister unter `http://<server>:9000` erreichbar. Spätere Updates behalten den Port.

**Docker auf Unraid**

1. Im Docker-Reiter auf das Symbol des Containers klicken → **Bearbeiten** (Edit).
2. **Weiteren Pfad, Port, Variable … hinzufügen** → Typ **Variable**, Schlüssel `ASPNETCORE_HTTP_PORTS`, Wert `9000`.
3. Das Feld **WebUI** auf `http://[IP]:9000/` ändern.
4. **Anwenden** klicken; der Container startet mit dem neuen Port neu.

Mit Host-Netzwerk gibt es keine Portzuordnung, deshalb wird der Port über die Variable geändert. Läuft auf Unraid schon ein anderes go2rtc oder Frigate, lassen sich auch die anderen Ports so umlegen: `LittleSister__Live__WebRtcPort` (statt 8555) und `LittleSister__Live__ApiPort` (statt 1984).

## Betrieb

### Live-Ansicht

Little Sister startet go2rtc selbst und hält dessen Streams mit den Kameras in Sync. Die go2rtc-API lauscht nur auf `127.0.0.1` und ist mit einem Passwort geschützt, das bei jedem Start neu entsteht (dafür ist go2rtc ab 1.9.12 nötig; Skript und Docker-Image bringen 1.9.14 mit). Nur die benötigten go2rtc-Module sind aktiv, Befehlsquellen wie `exec:` lassen sich über die API nicht anlegen. Der Browser bekommt Bilder ausschließlich über die angemeldete Little-Sister-API. Für WebRTC (Latenz unter einer Sekunde) muss Port **8555 TCP und UDP** erreichbar sein, sonst fällt der Player auf MSE zurück (etwas mehr Verzögerung). Fehlt go2rtc, ist nur die Live-Ansicht aus; die Aufnahme läuft weiter.

### Wiedergabe und Export

Unter **Aufnahmen** zeigt die Zeitleiste je Kamera und Tag, wann aufgenommen wurde; Lücken werden beim Abspielen übersprungen. Abgespielt wird per HLS direkt aus den gespeicherten Segmenten, ohne Umwandlung und ohne CPU-Last auf dem Server. Der Export setzt den markierten Zeitraum ebenfalls ohne Umwandlung zu einer MP4-Datei zusammen (ab dem Schlüsselbild vor dem Anfang, eine Datei je Kamera). Uhrzeiten richten sich nach der Zeitzone der Installation.

- **Mehrere Kameras:** Über **+ Kamera hinzufügen** laufen bis zu neun Kameras synchron über dieselbe Zeitleiste. Hat eine Kamera zur aktuellen Zeit keine Aufnahme, pausiert sie. Jede Kamera dekodiert im Browser; viele 4K-Kameras können einen schwachen Rechner überfordern.
- **Vorschaubilder:** Beim Überfahren der Zeitleiste erscheint ein Vorschaubild. Little Sister legt dafür je Segment einen Bildstreifen an (ein Bild alle 10 s, aus den Schlüsselbildern, wenig Rechenzeit; für alte Aufnahmen beim ersten Überfahren). Abschaltbar unter **Kameras → Speicher**.

### Aufnahme bei Bewegung

Je Kamera unter **Kameras → Bearbeiten**: Aufnahmeart **Dauerhaft**, **Bei Bewegung** oder **Aus**. Bewegung wird auf zwei Arten erkannt:

| Erkennung | Wie | Voraussetzung |
| --- | --- | --- |
| **Im Bild** (Standard) | ffmpeg dekodiert den Substream (5 Bilder/s, 80×60 Graustufen); Little Sister zählt Pixel, die deutlich vom gleitenden Hintergrund abweichen. Regler **Empfindlichkeit**: 1 = 10 % des Bildes, 50 ≈ 1,4 %, 100 = 0,2 %. Nach 3 s Ruhe endet die Bewegung; ändert sich fast das ganze Bild (Licht, Nachtsicht), zählt das nicht. | jede Kamera; Substream empfohlen. CPU: ca. 3 % eines Kerns bei 640×360, 6 % bei 1280×720 |
| **Von der Kamera (ONVIF)** | Die Kamera meldet Bewegung per ONVIF-Ereignis. | ONVIF-Adresse (`http://IP:Port`) und eingeschaltete Erkennung in der Kamera; viele günstige Kameras können das nur teilweise |

Mit **Nur in bestimmten Bereichen erkennen** wird das Standbild in 16×12 Felder geteilt; per Klicken und Ziehen markierte Felder werden überwacht, der Rest (Straße, Baum, Nachbargrundstück) ignoriert.

| Vorlauf | Verhalten |
| --- | --- |
| 0 s | ffmpeg startet erst mit der Bewegung und endet nach dem Nachlauf. Die ersten 1–3 s bis zum Verbindungsaufbau fehlen. |
| > 0 s | Der Stream läuft dauernd in einen kurzen Zwischenspeicher (`.buffer`); bei Bewegung wird das Stück davor übernommen. |

Der Nachlauf (0–600 s) bestimmt, wie lange nach der Bewegung weiter aufgenommen wird. Bewegungen erscheinen als gelbe Balken auf der Zeitleiste, **‹ Bewegung** und **Bewegung ›** springen dorthin. Im Kamerastatus bedeutet **Wartet auf Bewegung**, dass gerade nichts gespeichert wird. Bei Daueraufnahme werden Bewegungen nur per ONVIF markiert (die Bilderkennung läuft nur im Modus „Bei Bewegung“).

ONVIF-Meldungen holt Little Sister bevorzugt selbst ab (PullPoint). Kann die Kamera das nicht („ActionNotSupported“), schickt sie sie per HTTP an `http://<server>:<port>/api/onvif/events/<schlüssel>`. Dafür muss die Kamera den Server über den HTTP-Port erreichen; hinter NAT lässt sich die Adresse mit `LittleSister__Events__CallbackUrl` vorgeben.

### KI-Erkennung (optional)

Ab Werk aus; Dauer-, Bewegungs- und ONVIF-Aufnahme bleiben unverändert. Eingeschaltet gibt es je Kamera die zusätzliche Erkennungsart **KI-Erkennung**: Die Bilderkennung dient als Vorfilter, nur während einer Bewegung prüft ein Objekterkennungsmodell einige Bilder pro Sekunde und löst erst aus, wenn eine gewählte Objektart zu sehen ist. So lösen Schatten, Regen oder Blätter keine Aufnahme mehr aus. Alles läuft auf dem eigenen Server, es gehen keine Bilder ins Internet.

**Einrichten (einmalig, als Admin):**

1. **Einstellungen → KI-Erkennung** öffnen.
2. Unter **Modell** eine Größe wählen und **Herunterladen** klicken. Empfohlen ist **Ausgewogen** (D-FINE S). Ein Modell wird nicht mitgeliefert; das erste geladene wird automatisch ausgewählt.
3. **KI-Erkennung einschalten**. Der Status zeigt dann z. B. „Bereit auf Grafik (GPU): Intel UHD Graphics 730 (iGPU) · etwa 76 ms je Bild“.
4. Bei der Kamera unter **Kameras → Bearbeiten**: Aufnahme **Bei Bewegung**, Erkennungsart **KI-Erkennung**, Objektarten wählen, speichern.

| Modell | Größe | Zeit je Bild (i3-12100, Grafik / CPU) | Wofür |
| --- | --- | --- | --- |
| Schnell (D-FINE N) | ca. 15 MB | 25 / 22 ms | schwache Server, viele Kameras |
| **Ausgewogen (D-FINE S)** | ca. 41 MB | 66 / 79 ms | empfohlen |
| Genau (D-FINE M) | ca. 78 MB | 119 / 155 ms | kleine oder weit entfernte Objekte |
| Sehr genau (D-FINE L) | ca. 125 MB | nicht gemessen | starke Server |

Zustand in der Liste: **✓ Installiert** (grün), **⬇ Download verfügbar** (blau), **⊘ Offline** (rot, Download-Quelle nicht erreichbar). Die Modelle (Apache 2.0) kommen von Hugging Face und werden per Prüfsumme kontrolliert; sie liegen unter `<DataPath>/ai/models`.

**Einstellungen je Kamera:**

| Einstellung | Standard | Bedeutung |
| --- | --- | --- |
| Auslösen bei | Personen, Fahrzeuge | Gruppen Personen, Fahrzeuge (Auto, Lkw, Bus, Motorrad, Fahrrad), Tiere (Katze, Hund, Vogel) |
| Empfindlichkeit | Mittel | Niedrig = nur sehr sichere Treffer, Hoch = auch unsichere (übersieht weniger, mehr Fehlalarme) |
| Erweitert → Einzelne / weitere Objektarten | – | einzelne Klassen an- oder abwählen, weitere per englischem Namen (z. B. `horse`) |
| Erweitert → Bilder pro Sekunde | 2 (1–10) | wie oft während einer Bewegung geprüft wird |
| Erweitert → Mindestüberlappung | 30 % | so viel des Objekts muss im Erkennungsbereich liegen (nur mit Erkennungsbereichen) |
| Erweitert → Hauptstream für die KI | aus | höhere Auflösung für kleine Objekte, deutlich mehr Rechenzeit; Standard ist der Substream |
| Erweitert → Vorprüfung | 50 | Empfindlichkeit der Bewegungserkennung, die die KI anstößt |

**Rahmen im Live-Bild:** Bei Kameras mit KI-Erkennung zeigen Kachel und Einzelansicht die erkannten Objekte als Rahmen mit Objektart und Sicherheit (Personen grün, Fahrzeuge orange, Tiere violett; gestrichelt = außerhalb des Erkennungsbereichs, löst nicht aus). Solange ein Live-Bild offen ist, prüft die KI diese Kamera auch ohne Bewegung; aufgenommen wird trotzdem nur bei Bewegung. In der Einzelansicht blendet **Rahmen an/aus** sie aus, die Wahl merkt sich der Browser. Mehr **Bilder pro Sekunde** (Erweitert) lassen die Rahmen flüssiger folgen.

Die Aufnahme endet 5 s nach der letzten passenden Erkennung plus Nachlauf. Ein Objekt verlängert sie nur während einer Bewegung und bis 10 s danach; ein geparktes Auto hält die Aufnahme also nicht endlos offen. Weil erst geprüft wird, startet sie etwas später als bei reiner Bewegung; ein **Vorlauf** von einigen Sekunden sorgt dafür, dass der Anfang nicht fehlt. Ist die KI nicht verfügbar (ausgeschaltet, kein Modell, Fehler), nimmt die Kamera bei jeder Bewegung auf und die Kachel zeigt eine Warnung; nichts geht verloren.

**Hardware:**

| Weg | Intel-Grafik (iGPU) | CPU |
| --- | --- | --- |
| Docker (Unraid) | ja, Gerät `/dev/dri` hinzufügen, siehe [Docker auf Unraid](#docker-auf-unraid); fehlt eine Berechtigung, nennt die KI-Seite die nötige Einstellung | ja, ohne weitere Schritte |
| Ubuntu-Server (systemd) | ja: findet `install-ubuntu.sh` eine Intel-Grafik, fragt es, ob der OpenCL-Treiber (`intel-opencl-icd`, ca. 250 MB) installiert werden soll, und gibt dem Dienst nur Zugriff auf die Grafik-Renderknoten (Gruppe `render`). In einer VM muss die iGPU an die VM durchgereicht sein. | ja, ohne weitere Schritte |

Unter **Erweitert → Recheneinheit** lässt sich statt **Automatisch** (Grafik, sonst CPU) fest GPU oder CPU wählen. AMD-Prozessoren laufen über die CPU; Nvidia- und AMD-Grafikkarten werden noch nicht unterstützt. OpenVINO liegt im Programmordner unter `openvino/` (Docker-Image und Release-Paket).

**Eigenes Modell hochladen** (z. B. ohne Internet): unter **Erweitert → Eigenes Modell hochladen** eine `.onnx`-Datei wählen. Unterstützt werden die Modellfamilien D-FINE/RT-DETR und YOLOX; Little Sister erkennt die Familie selbst und prüft das Modell mit einem Testlauf. Die **Klassenliste** braucht man nur, wenn das Modell nicht die 80 Standard-Objektarten (COCO) kennt: dann eine Objektart pro Zeile, in der Reihenfolge, in der das Modell sie ausgibt. Für die Katalogmodelle die Datei unter ihrer Kennung hochladen (z. B. `dfine-s.onnx`), dann erscheint sie an ihrem Platz in der Liste.

### Kamera-Konfiguration exportieren und importieren

Admins sichern Kameras unter **Kameras → Alle Kameras exportieren** (oder einzeln beim Bearbeiten) als JSON und spielen sie über **Datei importieren …** wieder ein. Enthalten sind alle Einstellungen samt Erkennungsbereichen, aber keine Aufnahmen. Passwörter nur mit Haken **Passwörter mitexportieren**, dann im **Klartext** – die Datei also wie ein Passwort behandeln. Der Import legt immer neue Kameras an (bei gleichem Namen mit „(2)“ usw.); ist eine Kamera ungültig, wird keine angelegt.

### Ablage der Aufnahmen

```
recordings/<kamera-id>/<JJJJMMTT>/<HHMMSS>.mp4   fertige Segmente (Zeiten in UTC)
recordings/<kamera-id>/<JJJJMMTT>/<HHMMSS>.jpg   Vorschaubilder des Segments
recordings/<kamera-id>/.incoming/                 Segment, das gerade geschrieben wird
recordings/<kamera-id>/.buffer/                   Zwischenspeicher für den Vorlauf
recordings/.little-sister                         Kennung des Aufnahmeordners, nicht löschen
```

Segmente sind fragmentierte MP4-Dateien und lassen sich mit jedem Player öffnen. Beim Start liest Little Sister Segmente nach diesem Schema ein, die in der Datenbank fehlen (z. B. nach einer wiederhergestellten Datenbank); danach greift der Ringspeicher wie gewohnt. Alle Aufnahmen einer Kamera löscht ein Admin unter **Kameras → Kamera bearbeiten → Aufnahmen → Alle Aufnahmen löschen** (Bestätigung durch Eintippen des Kameranamens).

### Aufnahmeordner auf Netzfreigabe oder eigener Platte

> **Wichtig:** Die versteckte Datei `.little-sister` im Aufnahmeordner (sichtbar mit `ls -a`) kennzeichnet ihn als eingerichteten Aufnahmeordner. **Nicht löschen.**

Ist eine Freigabe (NFS, SMB, virtiofs) oder Platte beim Start nicht eingehängt, ist der Ordner nur der leere Einhängepunkt auf der Systemplatte. Ohne die Kennung würde Little Sister dorthin aufnehmen, die Systemplatte füllen und wegen der Freispeichergrenze alte Aufnahmen löschen. Fehlt `.little-sister`, gilt deshalb:

- Die Aufnahme pausiert (Kamerastatus „Fehler“: „Aufnahmeordner … nicht erreichbar oder nicht eingehängt“), der Ringspeicher löscht dort nichts.
- Live-Ansicht und Wiedergabe laufen weiter.
- Ist die Freigabe wieder da, startet die Aufnahme innerhalb von 30 s von selbst.

Die Kennung entsteht beim Einrichten oder Wechseln des Aufnahmeordners, bei älteren Installationen automatisch, wenn eine der 20 ältesten bekannten Aufnahmen im Ordner gefunden wird. Von Hand anlegen (nur wenn die Freigabe sicher eingehängt ist):

```fish
findmnt /srv/little-sister/recordings
sudo -u littlesister touch /srv/little-sister/recordings/.little-sister
```

| Zeile | Wirkung |
| --- | --- |
| `findmnt …` | zeigt, was dort eingehängt ist; keine Ausgabe = nicht eingehängt |
| `sudo -u littlesister touch …` | legt die Kennung als Dienstbenutzer an; die Aufnahme startet innerhalb von 30 s |

### Konfiguration

Einstellungen per Umgebungsvariable (doppelter Unterstrich trennt Ebenen): auf dem Ubuntu-Server in `/etc/little-sister/little-sister.env` (danach `sudo systemctl restart little-sister`), bei Docker als Variable des Containers. Bei Docker sind Daten- und Aufnahmeordner fest `/data` und `/recordings`.

| Variable | Standard | Bedeutung |
| --- | --- | --- |
| `ASPNETCORE_HTTP_PORTS` | `8080` | Port für Oberfläche und API |
| `LittleSister__DataPath` | `/var/lib/little-sister` | Datenbank, Schlüssel, Sicherungen |
| `LittleSister__DefaultRecordingsPath` | `/srv/little-sister/recordings` | Vorschlag im Einrichtungsassistenten |
| `LittleSister__Database__Provider` / `__ConnectionString` | `Sqlite` / Datei im Datenordner | Datenbank |
| `LittleSister__KeysPath` | `<DataPath>/keys` | Schlüssel für Cookies und Kamera-Passwörter, getrennt ablegbar |
| `LittleSister__Recording__SegmentSeconds` | `60` | Länge eines Aufnahmesegments |
| `LittleSister__Recording__FfmpegPath` | `ffmpeg` | Pfad zu ffmpeg |
| `LittleSister__Live__Go2rtcPath` | `go2rtc` | Pfad zu go2rtc |
| `LittleSister__Live__ApiPort` | `1984` | go2rtc-API, nur auf 127.0.0.1 |
| `LittleSister__Live__WebRtcPort` | `8555` | WebRTC-Port (TCP und UDP) |
| `LittleSister__Live__WebRtcCandidates__0` | leer | zusätzliche WebRTC-Adresse bei NAT, z. B. `192.168.1.10:8555` |
| `LittleSister__Events__CallbackUrl` | automatisch | Adresse für ONVIF-Meldungen der Kameras, z. B. `http://192.168.1.10:8080` |
| `LittleSister__Ai__OpenVinoPath` | `<Programm>/openvino` | Ordner mit den OpenVINO-Bibliotheken |
| `LittleSister__Ai__DataPath` | `<DataPath>/ai` | KI-Modelle und Übersetzungs-Cache |


## Lizenz

Copyright (c) 2026 Malte Hirte.

Little Sister ist freie Software unter der **GNU Affero General Public License, Version 3** (AGPL-3.0-only, Volltext in [LICENSE](LICENSE)).

- Jeder darf Little Sister nutzen, ändern und weitergeben, auch gewerblich. Wer es weitergibt oder eine geänderte Fassung über das Netzwerk für andere betreibt, muss den vollständigen Quellcode unter derselben Lizenz zugänglich machen.
- **Doppellizenz:** Wer Little Sister ohne die Pflichten der AGPL einsetzen möchte (zum Beispiel in einem geschlossenen Produkt), kann beim Urheber eine kommerzielle Lizenz anfragen.
- Mitgelieferte Fremdsoftware und ihre Lizenzen stehen in [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES).
- Neue Abhängigkeiten nur mit freizügiger Lizenz (MIT, BSD, Apache 2.0, PostgreSQL-Lizenz), damit die Doppellizenz möglich bleibt. Keine GPL-Bibliotheken im eigenen Prozess; ffmpeg wird nur als eigener Prozess gestartet.
- Beiträge Dritter nur mit Contributor License Agreement, siehe [CONTRIBUTING.md](CONTRIBUTING.md).
