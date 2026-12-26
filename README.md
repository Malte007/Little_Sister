# Little Sister

Selbst gehosteter Dienst für Überwachungskameras: Kameras verwalten, live ansehen, Aufnahmen in einem Ringspeicher ablegen und über eine Zeitleiste mit Bewegungsmarkern abspielen. Auf Wunsch erkennt eine **KI direkt auf dem eigenen Server** Personen, Fahrzeuge und Tiere und nimmt nur dann auf.

> **KI-Erkennung: weniger Fehlalarme, ohne Cloud**
>
> - Aufnahme nur bei Personen, Fahrzeugen oder Tieren, nicht bei Schatten, Regen oder Blättern im Wind.
> - Rahmen um erkannte Objekte im Live-Bild und in den Aufnahmen, farbig markierte Ereignisse auf der Zeitleiste.
> - Läuft komplett lokal, auf der Intel-Grafik im Prozessor oder auf dem Prozessor selbst. Es gehen keine Bilder ins Internet, ein Konto ist nicht nötig.
> - In wenigen Klicks eingerichtet, freie Modelle (Apache 2.0) per Klick laden, ab Werk aus. Mehr unter [KI-Erkennung](#ki-erkennung-optional).

| Live-Ansicht mit KI-Rahmen | Einzelansicht |
| --- | --- |
| ![Live-Ansicht mit vier Kameras und erkannten Personen](docs/screenshots/live.png) | ![Einzelansicht einer Kamera mit Rahmen um Personen und Fahrzeuge](docs/screenshots/live-einzel.png) |
| **Aufnahmen mit Zeitleiste** | **Kameras** |
| ![Synchrone Wiedergabe zweier Kameras mit Rahmen und grün markierten Personen-Ereignissen](docs/screenshots/aufnahmen.png) | ![Kameraliste mit Status, KI-Hinweis und Speicher](docs/screenshots/kameras.png) |
| **KI-Erkennung mit Erkennungsbereichen** | **KI testen** |
| ![Kamera bearbeiten: KI-Erkennung, Objektarten, Erkennungsbereiche](docs/screenshots/bewegung.png) | ![Testknopf auf der KI-Seite: aktuelles Bild mit erkannten Personen](docs/screenshots/ki-test.png) |
| **Übersicht anordnen** | **Am Handy** |
| ![Übersicht im Modus Anordnen: Gruppen, Griff zum Ziehen, Größe und Ausblenden](docs/screenshots/anordnen.png) | ![Handy: Übersicht mit Gruppen, Wiedergabe mit Tagesauswahl und Ereignissen, Live-Bild](docs/screenshots/handy.png) |

<sub>Screenshots mit einem öffentlichen Testvideo (Fußgänger), als vier Kameras eingespielt.</sub>

## Funktionen

- **KI-Erkennung** (optional, ab Werk aus): nimmt nur auf, wenn wirklich eine Person, ein Fahrzeug oder ein Tier im Bild ist. Rahmen im Live-Bild und in der Wiedergabe, Testknopf, Modellgröße wählbar (D-FINE, YOLOX). Rechnet auf dem eigenen Server (Intel-Grafik oder Prozessor) oder auf Wunsch auf einem eigenen KI-Server.
- **Kameras** per ONVIF-Suche oder RTSP-Adresse hinzufügen; Zugangsdaten verschlüsselt gespeichert; Konfiguration als JSON exportieren und importieren.
- **Live-Ansicht** über go2rtc (WebRTC, MSE als Rückfall): Kachelraster mit Substream (Gruppen, Reihenfolge und Größe frei anordnen), Einzelansicht mit voller Auflösung, Ton, Drehung und Vollbild. Kamerastatus live per SignalR.
- **Aufnahme** dauerhaft oder **bei Bewegung** (eigene Bilderkennung oder ONVIF-Ereignisse, Vor- und Nachlauf, Erkennungsbereiche). Kameras mit eigener KI (z. B. Reolink) können per ONVIF nur bei Personen, Fahrzeugen oder Tieren auslösen. Ein ffmpeg-Prozess je Kamera, Segmente ohne Umwandlung, Neustart bei Ausfall.
- **Ringspeicher** mit Kontingent je Kamera, maximaler Aufbewahrung und globaler Freispeichergrenze.
- **Wiedergabe**: Zeitleiste je Tag mit Vorschaubildern und Bewegungsmarkern, 1×–8×, bis zu neun Kameras synchron, Export eines Zeitraums als MP4.
- **Benachrichtigung per E-Mail**, sobald eine Aufnahme beginnt: mit Foto und dem, was erkannt wurde; jeder Benutzer wählt seine Kameras selbst.
- **Benutzer** mit Rollen Admin/Betrachter, Live-Bild und Aufnahmen je Kamera einzeln freigeben, Login per Cookie (Web) oder Token (Apps).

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

Little Sister gibt es als fertigen Container. Die Einrichtung läuft komplett über die Unraid-Oberfläche und dauert etwa zehn Minuten.

**Schritt 1: Zwei Ordner anlegen.** Little Sister braucht einen Ordner für die Aufnahmen und einen für seine eigenen Daten. Beide müssen **vor dem ersten Start** angelegt werden, sonst darf Little Sister dort nicht schreiben.

1. **Aufnahmen:** **Shares → Share hinzufügen** öffnen, als Name z. B. `aufnahmen` eingeben, bei **Primärer Speicher** das Array wählen und **Share hinzufügen** klicken.
2. **Daten:** Oben rechts das Ordnersymbol (Datei-Manager) öffnen, in den Ordner `appdata` gehen und einen **neuen Ordner** `little-sister` anlegen. Beim neuen Ordner **Besitzer ändern** wählen: Benutzer `nobody`, Gruppe `users`.

**Schritt 2: Container anlegen.** **Docker → Container hinzufügen** öffnen und oben rechts **Erweiterte Ansicht** einschalten. Diese Felder ausfüllen:

| Feld | Eintragen |
| --- | --- |
| Name | `little-sister` |
| Repository | `ghcr.io/malte007/little_sister:latest` |
| Netzwerktyp | `Host` |
| WebUI | `http://[IP]:8080/` |
| Zusätzliche Parameter | `--user 99:100 --security-opt no-new-privileges --cap-drop ALL` |

Dann unten dreimal **Weiteren Pfad, Port, Variable … hinzufügen** klicken und eintragen:

| Konfigurationstyp | Container-Pfad bzw. Schlüssel | Wert |
| --- | --- | --- |
| Pfad | `/data` | `/mnt/user/appdata/little-sister` |
| Pfad | `/recordings` | `/mnt/user/aufnahmen` (der Share aus Schritt 1) |
| Variable | `TZ` | `Europe/Berlin` |

Die Werte einfach so übernehmen. Was sie bedeuten, steht unten in den Fragen.

**Schritt 3 (nur für die KI-Erkennung): Intel-Grafik freigeben.** Wer die [KI-Erkennung](#ki-erkennung-optional) nutzen möchte und eine Intel-Grafik im Server hat, klickt noch einmal **Weiteren Pfad, Port, Variable … hinzufügen** und trägt ein: Konfigurationstyp **Gerät**, Wert `/dev/dri`. Ohne diesen Schritt rechnet die KI auf dem Prozessor, nur langsamer.

**Schritt 4: Starten.** **Anwenden** klicken. Unraid lädt Little Sister herunter und startet es. Danach im Docker-Reiter beim Container auf **WebUI** klicken und den Einrichtungsassistenten durchgehen. Den vorgeschlagenen Aufnahmeordner `/recordings` stehen lassen.

**Aktualisieren:** **Docker → Nach Updates suchen** klicken und beim Container **Update anwenden**. Einstellungen und Aufnahmen bleiben erhalten.

#### Fragen und Antworten zu Docker

<details>
<summary>Die Einrichtung meldet einen Fehler beim Aufnahmeordner, oder es gibt keine Aufnahmen</summary>

Meist gehört einer der beiden Ordner nicht dem Benutzer `nobody`. Das passiert, wenn der Container gestartet wurde, bevor die Ordner angelegt waren. Dann legt Unraid sie selbst an, aber mit dem Besitzer `root`. Abhilfe: im Datei-Manager beim Ordner `appdata/little-sister` (und ggf. beim Aufnahme-Share) **Besitzer ändern** auf `nobody` / `users`, dabei die Unterordner einschließen, und den Container neu starten. Wer möchte, stellt unter **Rechte ändern** zusätzlich ein, dass nur Besitzer und Gruppe lesen und schreiben dürfen.

</details>

<details>
<summary>Ich finde den Datei-Manager nicht</summary>

Ältere Unraid-Versionen haben ihn nicht eingebaut. Dann unter **Apps** das Plugin *Dynamix File Manager* installieren.

</details>

<details>
<summary>Warum kein Cache für den Aufnahme-Share?</summary>

Liegt der Share auf dem Cache, verschiebt der Mover die Aufnahmen regelmäßig aufs Array, während Little Sister weiter hineinschreibt. Das kostet unnötig Platz und Plattenaktivität. Deshalb als **Primärer Speicher** direkt das Array (oder einen eigenen Pool) wählen und keinen Mover einstellen.

</details>

<details>
<summary>Warum Netzwerktyp „Host“?</summary>

Damit die Kamerasuche (ONVIF, per Multicast) und das schnelle Live-Bild (WebRTC) ohne weitere Einstellungen funktionieren. Little Sister belegt damit direkt diese Ports auf dem Server: **8080** (Oberfläche), **8555 TCP/UDP** (Live-Bild) sowie **1984** und **18554** (beide nur intern). Ist einer davon schon belegt, siehe [Port nachträglich ändern](#port-nachträglich-ändern).

</details>

<details>
<summary>Was bedeuten die zusätzlichen Parameter?</summary>

- `--user 99:100` lässt den Container als Unraid-Standardbenutzer `nobody` (Gruppe `users`) laufen statt als `root`. Diesem Benutzer gehören auch die Shares, deshalb müssen die Ordner aus Schritt 1 ihm gehören.
- `--security-opt no-new-privileges --cap-drop ALL` nehmen dem Container alle Sonderrechte. Little Sister braucht keine, und ein Fehler im Container kann so nicht auf den Server übergreifen.

</details>

<details>
<summary>Welche Werte gibt es für die Zeitzone (TZ)?</summary>

`TZ` ist die Zeitzone des Containers. Little Sister schlägt sie bei der Ersteinrichtung vor, falls der Browser keine eigene liefert. Sie wird im Format „Kontinent/Stadt“ angegeben, zum Beispiel:

| Land | Wert |
| --- | --- |
| Deutschland | `Europe/Berlin` |
| Österreich | `Europe/Vienna` |
| Schweiz | `Europe/Zurich` |
| Niederlande | `Europe/Amsterdam` |
| Großbritannien | `Europe/London` |
| ohne Zeitzone | `UTC` |

Alle gültigen Werte stehen in der Spalte „TZ identifier“ dieser [Liste der Zeitzonen](https://en.wikipedia.org/wiki/List_of_tz_database_time_zones). Fehlt die Variable, läuft der Container in UTC. Das schadet nicht: Aufnahmen werden immer zeitzonenunabhängig gespeichert, und die Zeitzone für die Anzeige lässt sich jederzeit unter **Einstellungen → Allgemein** ändern.

</details>

<details>
<summary>Die KI-Seite zeigt „Little Sister darf die Grafik … nicht öffnen“</summary>

Auf manchen Servern darf nur eine bestimmte Gruppe die Grafik benutzen. Der Hinweis auf der Seite nennt dann einen Text wie `--group-add 18`. Diesen Text (mit der dort genannten Zahl) im Container unter **Bearbeiten** im Feld **Zusätzliche Parameter** hinten anhängen, z. B. `--user 99:100 --security-opt no-new-privileges --cap-drop ALL --group-add 18`, und **Anwenden**. Das gibt dem Container genau das Recht auf die Grafik, mehr nicht. Bei vielen Unraid-Servern erscheint der Hinweis gar nicht.

</details>

<details>
<summary>Anderer Docker-Server statt Unraid?</summary>

Die Datei `docker-compose.yml` im Repository enthält dieselben Einstellungen. Mit ihr lässt sich Little Sister auf jedem Docker-Server per Docker Compose starten (oder in Portainer als Stack einfügen).

</details>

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

Mit Host-Netzwerk gibt es keine Portzuordnung, deshalb wird der Port über die Variable geändert. Läuft auf Unraid schon ein anderes go2rtc oder Frigate, lassen sich auch die anderen Ports so umlegen: `LittleSister__Live__WebRtcPort` (statt 8555), `LittleSister__Live__ApiPort` (statt 1984) und `LittleSister__Live__RtspPort` (statt 18554).

## Betrieb

### Übersicht anordnen

Die Übersicht zeigt alle Kameras als Live-Kacheln. Ein Administrator kann sie über den Knopf **Anordnen** sortieren und in Gruppen aufteilen, zum Beispiel „Draußen“ und „Garage“. Die Anordnung gilt für alle Benutzer.

- **Verschieben:** Eine Kachel am Griff (sechs Punkte) an die gewünschte Stelle ziehen, auch in eine andere Gruppe. Alternativ die Gruppe im Auswahlfeld der Kachel wählen.
- **Gruppen:** **Gruppe hinzufügen** legt eine neue an, der Name lässt sich direkt im Feld ändern. Mit den Pfeilen wandert eine Gruppe nach oben oder unten, der Papierkorb löscht sie. Die Kameras einer gelöschten Gruppe bleiben erhalten und stehen dann unter „Weitere Kameras“.
- **Größe und Ausblenden:** Der Pfeil-Knopf zeigt eine Kamera doppelt so groß an, das Auge blendet sie in der Übersicht aus. Eine ausgeblendete Kamera nimmt weiter auf und bleibt in der Wiedergabe erreichbar.
- **Spalten:** Wie viele Kacheln nebeneinander stehen (Auto, 2, 3 oder 4). Am Handy steht immer eine Kachel pro Zeile.

Erst **Fertig** speichert die Anordnung, **Abbrechen** verwirft sie. Gibt es Gruppen, erscheinen oben in der Übersicht Knöpfe, mit denen jeder Benutzer nur eine Gruppe anzeigen kann. Diese Auswahl merkt sich jedes Gerät für sich.

### Kameras für Benutzer freigeben

Betrachter sehen zunächst alle Kameras. Ein Administrator kann das unter **Benutzer** einschränken: Beim gewünschten Benutzer auf **Bearbeiten** klicken und für jede Kamera **Live** und **Aufnahmen** ein- oder ausschalten.

- **Live aus:** Die Kamera ist für diesen Benutzer unsichtbar, auch in der Übersicht und in den Aufnahmen.
- **Nur Aufnahmen aus:** Der Benutzer sieht das Live-Bild, aber keine gespeicherten Aufnahmen.

Beim Hinzufügen einer Kamera steht im Formular **Sichtbar für: alle Nutzer**. Ein Klick darauf öffnet die Auswahl. Administratoren sehen immer alle Kameras.

### Benachrichtigung per E-Mail

Little Sister schickt auf Wunsch eine Mail, sobald eine Aufnahme beginnt, zum Beispiel „Person erkannt – Einfahrt“ mit Foto und Uhrzeit. Bei Kameras mit Daueraufnahme gibt es keine Mails.

**Einrichten (Administrator):** Unter **Einstellungen → Benachrichtigung → Mailserver und Versand** die Zugangsdaten eines Mailkontos eintragen, **Mails verschicken** einschalten und speichern. Die Daten stehen in der Hilfe deines Mail-Anbieters, meist unter „SMTP“ oder „Postausgang“. **Testmail senden** prüft die Angaben. Die Testmail geht an deine eigene Adresse, die du vorher unter **Meine Mails** einträgst.

**Mails bekommen (jeder Benutzer):** Unter **Einstellungen → Benachrichtigung** die eigene E-Mail-Adresse eintragen und speichern. Dort lässt sich auch die Sprache der Mails wählen (Deutsch oder Englisch), und die Mails lassen sich ganz oder für einzelne Kameras abschalten. Mit **Ruhezeiten** legt jeder Benutzer fest, an welchen Tagen und zu welcher Uhrzeit er keine Mails möchte. Sie werden später nicht nachgeschickt. Mails gibt es nur von Kameras, die der Benutzer sehen darf. Ein Administrator kann sie für Betrachter auch ganz sperren: gleich beim Anlegen oder später unter **Benutzer → Bearbeiten**.

**Störungen melden (Administratoren):** Administratoren sehen oben in der Menüleiste ein gelbes Warnzeichen, sobald etwas nicht stimmt. Ein Klick zeigt, was los ist, und führt zur passenden Einstellung. Ist alles wieder in Ordnung, verschwindet es von selbst. Zusätzlich kommt eine Mail, wenn die Störung beginnt und wenn sie vorbei ist. Abschalten lassen sich diese Mails unter **Mailserver und Versand** mit **Störungen an Admins melden**. Das Warnzeichen bleibt davon unberührt.

<details>
<summary>Welche Störungen werden gemeldet?</summary>

| Störung | Wann |
| --- | --- |
| Kamera offline | wenn eine Kamera 5 Minuten lang keine Verbindung hat; die Zeit ist unter **Mailserver und Versand** einstellbar |
| Aufnahmeordner nicht erreichbar | sofort; eine Meldung für alle Kameras zusammen |
| Speicher voll | erst wenn es keine alten Aufnahmen mehr zum Löschen gibt. Dass Little Sister alte Aufnahmen überschreibt, ist normal |
| KI ausgefallen | wenn die KI 2 Minuten lang gar nichts mehr erkennen kann, zum Beispiel weil das Modell fehlt. Rechnet sie nur auf dem Prozessor statt auf der Grafik, ist das keine Störung |

Als behoben gilt eine Störung erst, wenn eine Minute lang alles wieder läuft, beim Speicher fünf Minuten. So gibt es bei einem Wackelkontakt nicht ständig neue Mails.

Kameras, deren Aufnahme ausgeschaltet ist, werden nicht überwacht. Fallen der Server, das Internet oder der Mail-Anbieter selbst aus, kann Little Sister keine Mail schicken.

</details>

<details>
<summary>Wer bekommt die Mails zu Störungen?</summary>

Alle Administratoren, die unter **Meine Mails** eine Adresse eingetragen und **Mails erhalten** eingeschaltet haben. Diese Mails kommen auch in den Ruhezeiten.

</details>

<details>
<summary>Warum bekomme ich nicht für jede Aufnahme eine Mail?</summary>

Nach einer Mail macht Little Sister für diese Kamera eine Pause, ab Werk 5 Minuten. So füllt ein Baum im Wind nicht dein Postfach. Ein Administrator stellt die Dauer unter **Mailserver und Versand** als **Sperrzeit je Kamera** ein.

</details>

<details>
<summary>Auf dem Foto in der Mail ist noch kaum etwas zu sehen. Was hilft?</summary>

Das Foto entsteht normalerweise sofort, wenn die Aufnahme beginnt. Ein Administrator kann unter **Mailserver und Versand** bei **Foto nach** einstellen, wie viele Sekunden Little Sister damit wartet (höchstens 60 Sekunden). Die Mail kommt entsprechend später. Das Foto zeigt immer das Bild zu diesem Zeitpunkt, auch wenn die Aufnahme dann schon zu Ende ist. Bei Kameras ohne KI-Erkennung kann es einige Sekunden später werden, weil Little Sister dort auf das nächste vollständige Bild der Kamera wartet.

</details>

<details>
<summary>Der Mailserver lehnt mein Passwort ab. Was hilft?</summary>

Viele Anbieter erlauben fremden Programmen nicht das normale Passwort. Lege dann in deinem Mailkonto ein eigenes **App-Passwort** an und trage es in Little Sister ein. Manchmal muss der Versand über SMTP dort auch erst eingeschaltet werden.

</details>

<details>
<summary>Wie funktioniert der Versand technisch?</summary>

Mails laufen über eine eigene Warteschlange, Aufnahme und Erkennung warten nie darauf. Bei Kameras mit KI-Erkennung ist das Foto genau das Bild, in dem die KI etwas gefunden hat. Bei den übrigen ist es ein Standbild aus dem Substream. Ist der Mailserver nicht erreichbar, versucht Little Sister es noch zweimal; danach steht der Grund im Protokoll.

Das SMTP-Passwort liegt verschlüsselt in der Datenbank und wird weder angezeigt noch protokolliert. Mit der Verschlüsselung **Automatisch** sendet Little Sister es nur über eine gesicherte Verbindung. Bei **Eine Mail an alle (BCC)** sehen die Empfänger die Adressen der anderen nicht. Sind verschiedene Sprachen gewählt, geht eine Mail je Sprache hinaus.

</details>

### Live-Ansicht

Ein Klick auf eine Kamera in der Übersicht öffnet die Einzelansicht. Unten im Bild liegt eine Leiste mit Schaltern für **Ton**, **KI-Rahmen** und **HD** (volle Auflösung). Ein blau gefüllter Schalter ist eingeschaltet, ein weiterer Klick schaltet ihn wieder aus. Daneben öffnet **Aufnahmen** die Wiedergabe dieser Kamera, und der Knopf ganz rechts schaltet auf Vollbild. Am Handy steht die Leiste unter dem Bild und ist zunächst eingeklappt: Ein Tipp auf **Live-Steuerung** klappt die Schalter auf, das Vollbild-Symbol daneben ist immer zu sehen.

Am Handy öffnet das Symbol mit den drei Strichen oben links das Menü mit allen Seiten, den Einstellungen und dem Abmelden.

Tipp fürs Handy: Öffne Little Sister im Browser und wähle im Browser-Menü **Zum Startbildschirm hinzufügen**. Danach liegt Little Sister mit eigenem Symbol neben deinen Apps.

Little Sister startet go2rtc selbst und hält dessen Streams mit den Kameras in Sync. Die go2rtc-API lauscht nur auf `127.0.0.1` und ist mit einem Passwort geschützt, das bei jedem Start neu entsteht (dafür ist go2rtc ab 1.9.12 nötig; Skript und Docker-Image bringen 1.9.14 mit). Nur die benötigten go2rtc-Module sind aktiv, Befehlsquellen wie `exec:` lassen sich über die API nicht anlegen. Der Browser bekommt Bilder ausschließlich über die angemeldete Little-Sister-API. Für WebRTC (Latenz unter einer Sekunde) muss Port **8555 TCP und UDP** erreichbar sein, sonst fällt der Player auf MSE zurück (etwas mehr Verzögerung). Fehlt go2rtc, ist nur die Live-Ansicht aus; die Aufnahme läuft weiter.

**Nur eine Verbindung zur Kamera:** Little Sister holt das Bild jeder Kamera nur einmal ab und verteilt es selbst an Aufnahme, Live-Bild, Bewegungs- und KI-Erkennung. Das schont die Kamera und ihr Netzwerk, und Kameras, die nur einen Zugriff gleichzeitig erlauben, funktionieren damit überhaupt erst. Die Einstellung ist ab Werk an und steht beim Bearbeiten einer Kamera im Reiter **Kamera** ganz unten unter **Erweiterte Einstellungen**.

<details>
<summary>Wann sollte ich „Nur eine Verbindung zur Kamera“ ausschalten?</summary>

Normalerweise nie. Ausschalten hilft nur, wenn bei einer Kamera die Aufnahme damit nicht startet oder immer wieder abbricht. Dann holen Aufnahme und Erkennung das Bild wieder jeweils direkt von der Kamera, wie in älteren Versionen.

</details>

<details>
<summary>Meine Kamera erlaubt nur eine einzige Verbindung. Was muss ich einstellen?</summary>

Lass beim Bearbeiten der Kamera das Feld **Substream** leer und lass „Nur eine Verbindung zur Kamera“ eingeschaltet. Dann holt Little Sister nur den Hauptstream ab und nutzt ihn für alles: Aufnahme, Live-Bild, Kacheln in der Übersicht, Bewegungs- und KI-Erkennung.

Warum: Mit eingetragenem Substream holt Little Sister zwei Streams von der Kamera ab, den Hauptstream (Aufnahme, HD-Live-Bild) und den Substream (Kacheln, Erkennung). Jeder Stream wird nur einmal abgeholt, auch wenn du im Live-Bild auf HD umschaltest. Das sind dann aber trotzdem zwei Verbindungen.

Ohne Substream braucht das Live-Bild in der Übersicht mehr Bandbreite, und die Bewegungserkennung braucht etwas mehr Rechenzeit, weil sie das große Bild verkleinern muss.

</details>

<details>
<summary>Das Live-Bild erscheint erst nach vielen Sekunden. Was hilft?</summary>

Kameras schicken nur ab und zu ein vollständiges Bild und dazwischen nur die Änderungen. Ein neuer Zuschauer muss auf das nächste vollständige Bild warten. Wie oft es kommt, stellst du in der Weboberfläche der Kamera ein, meist bei den Video-Einstellungen unter **I-Frame-Intervall**, **Keyframe-Intervall** oder **GOP**. Gut ist ein Vollbild alle 1 bis 2 Sekunden. Zählt die Kamera in Bildern statt Sekunden, nimm das Ein- bis Zweifache der Bildrate, zum Beispiel 25 bis 50 bei 25 Bildern pro Sekunde. Stelle es für Haupt- und Substream ein.

</details>

<details>
<summary>Wie funktioniert „Nur eine Verbindung zur Kamera“ technisch?</summary>

Aufnahme und Erkennung lesen den RTSP-Restream von go2rtc, der nur auf `127.0.0.1` (Port 18554, änderbar über `LittleSister__Live__RtspPort`) lauscht. Startet go2rtc neu, setzt die Aufnahme dieser Kameras für ein paar Sekunden aus. Fehlt go2rtc ganz, verbindet Little Sister direkt.

</details>

### Wiedergabe und Export

Unter **Aufnahmen** zeigt die Zeitleiste je Kamera und Tag, wann aufgenommen wurde; Lücken werden beim Abspielen übersprungen. Abgespielt wird per HLS direkt aus den gespeicherten Segmenten, ohne Umwandlung und ohne CPU-Last auf dem Server. Der Export setzt den markierten Zeitraum ebenfalls ohne Umwandlung zu einer MP4-Datei zusammen (ab dem Schlüsselbild vor dem Anfang, eine Datei je Kamera). Uhrzeiten richten sich nach der Zeitzone der Installation. Ein Administrator kann sie jederzeit unter **Einstellungen → Allgemein** ändern. Aufnahmen bleiben dabei gültig, nur die Anzeige verschiebt sich.

- **Mehrere Kameras:** Über **+ Kamera hinzufügen** laufen bis zu neun Kameras synchron über dieselbe Zeitleiste. Hat eine Kamera zur aktuellen Zeit keine Aufnahme, pausiert sie. Jede Kamera dekodiert im Browser; viele 4K-Kameras können einen schwachen Rechner überfordern.
- **Bedienung:** Unter dem Video springen die Knöpfe zum vorigen oder nächsten Ereignis oder 10 Sekunden zurück oder vor. Der große Knopf spielt ab oder pausiert. Daneben stellst du die Geschwindigkeit ein (1× bis 8×).
- **Ereignisse:** Unter der Zeitleiste listet Little Sister alle Ereignisse des Tages mit Vorschaubild, Uhrzeit, Dauer und dem, was erkannt wurde (z. B. Person oder Auto). Mit den Knöpfen darüber filterst du nach Personen, Fahrzeugen, Tieren oder einfacher Bewegung. Ein Klick auf ein Ereignis springt dorthin und wählt es gleich für den Export aus.
- **Am Handy:** Die Tage stehen oben zum Antippen, ältere Tage findest du über das Kalender-Symbol. Es läuft immer eine Kamera, gewechselt wird über die Auswahl über dem Video. Die Zeitleiste ziehst du mit dem Finger unter der weißen Linie durch, beim Loslassen springt das Video dorthin. Lässt du in einer Lücke los, bleibt die Linie dort stehen und nichts läuft; nur wenn die nächste Aufnahme ganz nah ist (etwa eine Fingerbreite), rastet sie dort ein. **Abspielen** in einer Lücke startet bei der nächsten Aufnahme. **Exportieren** öffnet ein Fenster von unten zum Herunterladen.
- **Vorschaubilder:** Beim Überfahren der Zeitleiste erscheint ein Vorschaubild. Little Sister legt dafür je Segment einen Bildstreifen an (ein Bild alle 10 s, aus den Schlüsselbildern, wenig Rechenzeit; für alte Aufnahmen beim ersten Überfahren). Abschaltbar unter **Einstellungen → Kameras → Speicher**.

### Aufnahme bei Bewegung

Je Kamera unter **Einstellungen → Kameras → Bearbeiten → Aufnahme**: **Dauerhaft**, **Bei Bewegung** oder **Aus**. Bewegung wird auf zwei Arten erkannt:

| Erkennung | Wie | Voraussetzung |
| --- | --- | --- |
| **Im Bild** (Standard) | ffmpeg dekodiert den Substream (5 Bilder/s, 80×60 Graustufen); Little Sister zählt Pixel, die deutlich vom gleitenden Hintergrund abweichen. Regler unter **Empfindlichkeit**: 1 = 10 % des Bildes, 50 ≈ 1,4 %, 100 = 0,2 %. Nach 3 s Ruhe endet die Bewegung; ändert sich fast das ganze Bild (Licht, Nachtsicht), zählt das nicht. | jede Kamera; Substream empfohlen. CPU: ca. 3 % eines Kerns bei 640×360, 6 % bei 1280×720 |
| **Von der Kamera** | Die Kamera meldet Bewegung per ONVIF-Ereignis. | ONVIF-Adresse (`http://IP:Port`) und eingeschaltete Erkennung in der Kamera; viele günstige Kameras können das nur teilweise |


Mit **Nur in bestimmten Bereichen erkennen** wird das Standbild in 16×12 Felder geteilt; per Klicken und Ziehen markierte Felder werden überwacht, der Rest (Straße, Baum, Nachbargrundstück) ignoriert.

| Vorlauf | Verhalten |
| --- | --- |
| 0 s | Der Stream läuft dauernd, gemerkt werden nur die letzten Sekunden im Arbeitsspeicher. Die Aufnahme beginnt mit dem letzten Vollbild vor der Bewegung (je nach Kamera meist 1–5 s davor, denn ein Video kann nur mit einem Vollbild anfangen), ohne Bewegung wird nichts auf die Platte geschrieben. Ist im Arbeitsspeicher kein Platz (Docker: `/dev/shm`, meist 64 MB), dient `.buffer` im Aufnahmeordner. |
| > 0 s | Der Stream läuft dauernd in einen kurzen Zwischenspeicher (`.buffer`); bei Bewegung wird das Stück davor übernommen. |

Der Nachlauf (0–600 s) bestimmt, wie lange nach der Bewegung weiter aufgenommen wird. Bewegungen erscheinen als gelbe Balken auf der Zeitleiste, **‹ Bewegung** und **Bewegung ›** springen dorthin. Im Kamerastatus bedeutet **Wartet auf Bewegung**, dass gerade nichts gespeichert wird. Bei Daueraufnahme werden Bewegungen nur per ONVIF markiert (die Bilderkennung läuft nur im Modus „Bei Bewegung“).

ONVIF-Meldungen holt Little Sister bevorzugt selbst ab (PullPoint). Kann die Kamera das nicht („ActionNotSupported“), schickt sie sie per HTTP an `http://<server>:<port>/api/onvif/events/<schlüssel>`. Dafür muss die Kamera den Server über den HTTP-Port erreichen; hinter NAT lässt sich die Adresse mit `LittleSister__Events__CallbackUrl` vorgeben.

#### Kameras mit eigener KI (z. B. Reolink)

Manche Kameras erkennen selbst, ob eine Person, ein Auto oder ein Tier im Bild ist. Little Sister kann das nutzen: Dann wird nur aufgenommen, wenn die Kamera wirklich so etwas erkannt hat, und nicht mehr bei jedem Schatten, Regentropfen oder Blatt im Wind. Das kostet den Server keine Rechenleistung.

So richtest du es ein:

1. In der App oder Weboberfläche der Kamera die gewünschte Erkennung einschalten (z. B. „Person“).
2. In Little Sister unter **Einstellungen → Kameras** bei der Kamera **Bearbeiten** wählen und den Reiter **Aufnahme** öffnen.
3. **Bei Bewegung** und darunter **Von der Kamera** wählen; die ONVIF-Adresse muss eingetragen sein.
4. Little Sister fragt jetzt kurz bei der Kamera nach, was sie erkennen kann. Nach ein paar Sekunden erscheint **Auslösen bei**.
5. Einschalten, wobei aufgenommen werden soll, z. B. **Personen**, und **Speichern**.

| Eingeschaltet | Aufnahme startet |
| --- | --- |
| nichts | bei jeder Bewegung, die die Kamera meldet (wie bisher) |
| z. B. **Personen** | nur, wenn die Kamera eine Person erkennt; reine Bewegung zählt dann nicht mehr |

Bei Kameras ohne eigene KI erscheint die Auswahl gar nicht, dort ändert sich nichts. Wie zuverlässig die Erkennung ist, hängt von der Kamera ab.

<details>
<summary>Woher weiß Little Sister, was die Kamera erkennen kann?</summary>

Zuerst fragt Little Sister die Kamera per ONVIF nach ihren Meldungen. Reolink verrät die KI dabei nicht. Deshalb meldet sich Little Sister bis zu 4 Sekunden für die Meldungen der Kamera an: Gleich nach dem Anmelden schickt die Kamera den aktuellen Zustand jeder Erkennung („Person: nein“ usw.). Daran sieht Little Sister, welche Erkennungen es gibt. Während die Kamera läuft, merkt sich Little Sister außerdem jede gemeldete Erkennung.
</details>

### KI-Erkennung (optional)

Die normale Bewegungserkennung startet bei jeder Veränderung im Bild eine Aufnahme, also auch bei Schatten, Regen oder Blättern im Wind. Mit der KI-Erkennung schaut Little Sister bei einer Bewegung zusätzlich hin, **was** sich bewegt, und nimmt nur auf, wenn es eine Person, ein Fahrzeug oder ein Tier ist. So gibt es weniger überflüssige Aufnahmen.

- Die KI ist ab Werk **ausgeschaltet**. Wer sie nicht nutzt, merkt nichts davon; alles andere funktioniert wie bisher.
- Alles bleibt auf dem eigenen Server. Es gehen keine Bilder ins Internet, ein Konto ist nicht nötig.
- Fällt die KI einmal aus, nimmt die Kamera wie bisher bei jeder Bewegung auf. Es geht nichts verloren.

**Einrichten** (einmalig, als Admin):

1. Im Menü **Einstellungen → KI-Erkennung** öffnen.
2. Unter **Modell** den empfohlenen Eintrag **Ausgewogen** auswählen und **Herunterladen** klicken. Das Modell ist die Datei, mit der die KI Dinge erkennt; sie wird einmal geladen (rund 40 MB).
3. **KI-Erkennung einschalten** klicken. Oben steht dann „Bereit“.
4. Unter **Einstellungen → Kameras** bei der gewünschten Kamera **Bearbeiten** wählen und den Reiter **Aufnahme** öffnen: **Bei Bewegung**, darunter **Mit KI**, einschalten, was erkannt werden soll, und **Speichern**.

Fertig. Im Live-Bild dieser Kamera erscheinen jetzt Rahmen um erkannte Personen, Fahrzeuge und Tiere.

**Einstellungen je Kamera:**

| Einstellung | Was sie bewirkt |
| --- | --- |
| Auslösen bei | Was eine Aufnahme starten soll: Personen, Fahrzeuge und/oder Tiere. Standard: Personen und Fahrzeuge. |
| Empfindlichkeit | **Niedrig** nimmt nur bei ganz sicheren Treffern auf. **Hoch** nimmt auch bei unsicheren auf: verpasst weniger, löst aber öfter grundlos aus. Standard: **Mittel**. |

Alles unter **Erweiterte Einstellungen** kann auf dem Standard bleiben; was es bedeutet, steht unten in den Fragen.

**Rahmen im Live-Bild:** Erkannte Objekte bekommen einen farbigen Rahmen mit Namen und einer Prozentzahl, wie sicher sich die KI ist: **grün** Personen, **orange** Fahrzeuge, **violett** Tiere. Ein **gestrichelter** Rahmen liegt außerhalb des Erkennungsbereichs und startet keine Aufnahme. In der Einzelansicht und in der Wiedergabe blendet der Schalter **KI-Rahmen** sie aus und wieder ein.

**In den Aufnahmen:** Die Rahmen werden mitgespeichert und erscheinen auch beim Abspielen, bei mehreren Kameras in jedem Bild. Auf der Zeitleiste sind Bewegungen mit erkannten Objekten eingefärbt (grün Personen, orange Fahrzeuge, violett Tiere); beim Überfahren steht dabei, was erkannt wurde. Die Rahmen werden zusammen mit den Aufnahmen gelöscht.

**Testen:** Auf der KI-Seite prüft **Bild prüfen** das aktuelle Bild einer Kamera und zeigt, was die KI darin findet und wie lange sie dafür braucht. So lässt sich vorab sehen, ob eine Kamera gut erkannt wird.

**Gut zu wissen:**

- Die KI muss erst hinsehen, bevor sie auslöst. Ein **Vorlauf** von ein paar Sekunden (in den Kamera-Einstellungen) zeigt auch, was davor geschah.
- Ein geparktes Auto oder eine stillstehende Person hält die Aufnahme nicht endlos offen: Aufgenommen wird nur, solange sich etwas bewegt, und bis 10 Sekunden danach.
- Zeigt die Kachel einer Kamera eine gelbe Warnung, ist die KI gerade nicht bereit (ausgeschaltet, kein Modell, Fehler). Die Kamera nimmt dann bei jeder Bewegung auf.
- Die KI rechnet am schnellsten auf der Intel-Grafik im Prozessor. Bei Docker auf Unraid muss man ihr die Grafik einmal freigeben, siehe [Docker auf Unraid](#docker-auf-unraid). Ohne Freigabe läuft sie auf dem Prozessor, nur etwas langsamer.

#### Fragen und Antworten zur KI

<details>
<summary>Welches Modell soll ich nehmen?</summary>

**Ausgewogen** passt fast immer. Die größeren Modelle erkennen kleine oder weit entfernte Objekte besser, brauchen aber mehr Rechenzeit.

| Modell | Größe | Zeit je Bild (i3-12100, Grafik / CPU) | Wofür |
| --- | --- | --- | --- |
| Schnell (D-FINE N) | ca. 15 MB | 25 / 22 ms | schwache Server, viele Kameras |
| **Ausgewogen (D-FINE S)** | ca. 41 MB | 66 / 79 ms | empfohlen |
| Genau (D-FINE M) | ca. 78 MB | 119 / 155 ms | kleine oder weit entfernte Objekte |
| Sehr genau (D-FINE L) | ca. 125 MB | nicht gemessen | starke Server |
| YOLOX Nano / Tiny | ca. 4 / 20 MB | nicht gemessen | sehr schwache Server |
| YOLOX S | ca. 36 MB | 42 / 66 ms | Alternative zu D-FINE S |
| YOLOX M / L | ca. 101 / 217 MB | nicht gemessen | Alternative zu D-FINE M / L |

Die YOLOX-Modelle sind eine ältere Modellreihe: etwas schneller, erkennen aber weniger zuverlässig als D-FINE gleicher Größe. Die bekannten YOLO-Modelle von Ultralytics (YOLOv5, v8, 11) gibt es absichtlich nicht: Ihre Lizenz (AGPL) verträgt sich nicht mit der Lizenz von Little Sister.

Die KI-Seite zeigt nach dem Einschalten, wie lange ein Bild auf dem eigenen Server dauert. Unter 100 ms ist gut.

</details>

<details>
<summary>Was bedeuten die Zeichen in der Modellliste?</summary>

**✓ Installiert** (grün): liegt auf dem Server. **⬇ Download verfügbar** (blau): kann per Klick geladen werden. **⊘ Offline** (rot): die Download-Quelle ist gerade nicht erreichbar; später noch einmal versuchen oder das Modell selbst hochladen (siehe unten).

</details>

<details>
<summary>Wie genau entscheidet die KI, wann aufgenommen wird?</summary>

Die normale Bewegungserkennung läuft als Vorfilter weiter. Nur während einer Bewegung prüft das Modell einige Bilder pro Sekunde (Standard 2) und löst aus, sobald eine gewählte Objektart sicher genug erkannt ist. Die Aufnahme endet 5 s nach der letzten passenden Erkennung plus Nachlauf. Ein Objekt verlängert sie nur während einer Bewegung und bis 10 s danach. Solange jemand die Einzelansicht einer Kamera offen hat, prüft die KI sie auch ohne Bewegung (mindestens 5 Bilder/s), damit die Rahmen flüssig folgen; aufgenommen wird trotzdem nur bei Bewegung. In der Übersicht mit allen Kameras passiert das nicht: Dort erscheinen Rahmen nur, wenn die KI wegen einer Bewegung ohnehin prüft. So bleibt der Server entlastet, auch wenn die Übersicht lange offen ist.

</details>

<details>
<summary>Was bedeuten die „Erweiterten Einstellungen“?</summary>

| Einstellung | Standard | Bedeutung |
| --- | --- | --- |
| Einzelne / weitere Objektarten | – | einzelne Arten an- oder abwählen (z. B. nur Auto, kein Fahrrad), weitere per englischem Namen (z. B. `horse`). Die Gruppen: Fahrzeuge = Auto, Lkw, Bus, Motorrad, Fahrrad; Tiere = Katze, Hund, Vogel |
| Bilder pro Sekunde | 2 (1–10) | wie oft während einer Bewegung geprüft wird; mehr = dichtere Prüfung, mehr Rechenzeit. Über 5 beginnt die KI einige Sekunden später (siehe Hauptstream) |
| Mindestüberlappung | 30 % | so viel des Objekts muss im Erkennungsbereich liegen (nur mit Erkennungsbereichen) |
| Hauptstream für die KI | aus | höhere Auflösung für kleine Objekte, deutlich mehr Rechenzeit; Standard ist der Substream. Mit dem Hauptstream beginnt die KI nach einer Bewegung erst einige Sekunden später zu prüfen, weil sie auf das nächste Vollbild der Kamera warten muss. Beim Substream bekommt sie die Bilder sofort von der Bewegungserkennung |
| Bewegungs-Vorprüfung | 50 | Empfindlichkeit der Bewegungserkennung, die die KI anstößt |

Auf der KI-Seite gibt es außerdem **Erweiterte Einstellungen → Recheneinheit**: **Automatisch** (Grafik, sonst CPU) oder fest GPU bzw. CPU.

</details>

<details>
<summary>Welche Hardware wird unterstützt?</summary>

| Weg | Intel-Grafik (iGPU) | CPU |
| --- | --- | --- |
| Docker (Unraid) | ja, Gerät `/dev/dri` freigeben, siehe [Docker auf Unraid](#docker-auf-unraid); fehlt eine Berechtigung, nennt die KI-Seite die nötige Einstellung | ja, ohne weitere Schritte |
| Ubuntu-Server | ja: findet das Installationsskript eine Intel-Grafik, fragt es, ob der Grafiktreiber für die KI (`intel-opencl-icd`, ca. 250 MB) installiert werden soll, und gibt dem Dienst nur Zugriff auf die Grafik. Erkennt der Treiber aus Ubuntu die Grafik nicht (z. B. bei N100/N150 auf Ubuntu 24.04), bietet es einen neueren Treiber aus dem Intel-Graphics-PPA an; bei Nein läuft die KI auf der CPU. In einer VM muss die iGPU an die VM durchgereicht sein. | ja, ohne weitere Schritte |

AMD-Prozessoren laufen über die CPU. Nvidia- und AMD-Grafikkarten unterstützt Little Sister selbst noch nicht. Eine Nvidia-Karte lässt sich aber über einen [eigenen KI-Server](#ki-auf-einem-eigenen-ki-server-für-fortgeschrittene) mit NVIDIA Triton nutzen (noch ungetestet). Für AMD-Grafikkarten gibt es bisher keinen fertigen KI-Server.

</details>

<details>
<summary>Welche Technik steckt dahinter?</summary>

Die Erkennung läuft mit Intels [OpenVINO](https://github.com/openvinotoolkit/openvino) (Apache 2.0), das im Docker-Image und im Release-Paket im Programmordner unter `openvino/` liegt; das Docker-Image ist dadurch rund 380 MB größer. Die Modelle sind D-FINE und YOLOX (beide Apache 2.0), trainiert auf den 80 Objektarten des COCO-Datensatzes. D-FINE kommt von Hugging Face, YOLOX aus dem offiziellen GitHub-Release; beide werden per Prüfsumme kontrolliert und unter `<DataPath>/ai/models` abgelegt. Beim ersten Start auf der Grafik übersetzt OpenVINO das Modell einige Sekunden lang und merkt sich das Ergebnis für spätere Starts.

</details>

<details>
<summary>Kann ich ein eigenes Modell verwenden, z. B. ohne Internet?</summary>

Ja: auf der KI-Seite unter **Erweiterte Einstellungen → Eigenes Modell hochladen** eine `.onnx`-Datei wählen. Unterstützt werden die Modellfamilien D-FINE/RT-DETR und YOLOX; Little Sister erkennt die Familie selbst und prüft das Modell mit einem Testlauf. Eine Katalogdatei unter ihrer Kennung hochladen (z. B. `dfine-s.onnx` oder `yolox-s.onnx`), dann erscheint sie an ihrem Platz in der Liste.

Die **Klassenliste** braucht man nur, wenn das Modell nicht die 80 Standard-Objektarten (COCO) kennt: dann eine Objektart pro Zeile, in der Reihenfolge, in der das Modell sie ausgibt.

</details>

<details>
<summary>Kann die KI auf einem anderen Rechner oder einer Grafikkarte laufen?</summary>

Ja, über einen eigenen **KI-Server**, siehe den nächsten Abschnitt. Das lohnt sich nur, wenn ein anderer Rechner oder eine Grafikkarte deutlich mehr Rechenleistung hat. Für die meisten Server ist der eingebaute Weg einfacher und genauso schnell.

</details>

#### KI auf einem eigenen KI-Server (für Fortgeschrittene)

Statt in Little Sister kann die KI auch in einem eigenen Container rechnen, z. B. um eine Nvidia-Grafikkarte zu nutzen. Little Sister spricht dafür das offene **Open Inference Protocol (KServe V2)**. Fällt der KI-Server aus, nimmt die Kamera wie bei jeder KI-Störung bei jeder Bewegung auf. Little Sister versucht es dann alle 15 Sekunden erneut.

| Grafik | KI-Server | Stand |
| --- | --- | --- |
| Intel (iGPU, Arc) oder nur Prozessor | [OpenVINO Model Server](https://docs.openvino.ai/2026/model-server/ovms_what_is_openvino_model_server.html) | getestet (UHD 730) |
| Nvidia (GeForce, RTX …) | [NVIDIA Triton](https://github.com/triton-inference-server/server) | beschrieben, noch ungetestet |
| AMD (Radeon) | keiner fertig nutzbar | AMDs [Triton für ROCm](https://rocm.docs.amd.com/projects/triton-inference-server/en/docs-26.11/install/triton-inference-server-install.html) unterstützt nur Rechenzentrums-Karten (Instinct MI300 und neuer), keine Radeon-Karten |

Bei Intel-Grafik ist der eingebaute Weg genauso schnell. Der OpenVINO Model Server ist vor allem zum Ausprobieren gedacht oder für einen zweiten Rechner.

**Schritt 1: Modell bereitlegen** (für alle KI-Server gleich). Auf der KI-Seite von Little Sister das Modell **YOLOX S** herunterladen, falls noch nicht geschehen. Dann im Unraid-Datei-Manager unter `appdata` einen Ordner für den KI-Server anlegen (`ovms` bzw. `triton`), darin `yolox_s` und darin `1`. Die Datei `appdata/little-sister/ai/models/yolox-s/model.onnx` in diesen Ordner `1` kopieren. Der Ordnername `yolox_s` ist später der **Modellname**. D-FINE-Modelle gehen genauso (Ordner z. B. `dfine_s`).

**Schritt 2a: Intel – OpenVINO Model Server anlegen.** **Docker → Container hinzufügen**, **Erweiterte Ansicht** einschalten und eintragen:

| Feld | Eintragen |
| --- | --- |
| Name | `ovms` |
| Repository | `openvino/model_server:latest-gpu` |
| Netzwerktyp | `Bridge` |
| Zusätzliche Parameter | `--user 99:100` |
| Post Arguments | `--model_path /models/yolox_s --model_name yolox_s --rest_port 8000 --target_device GPU` |

Dazu über **Weiteren Pfad, Port, Variable … hinzufügen**: **Port** Container `8000`, Host `8000`. **Pfad** Container `/models`, Host `/mnt/user/appdata/ovms`. **Gerät** `/dev/dri`. Dann **Anwenden**. Ohne Intel-Grafik das Gerät weglassen und am Ende `--target_device CPU` schreiben.

**Schritt 2b: Nvidia – Triton anlegen.** Zuerst unter **Apps** das Plugin **Nvidia Driver** installieren und den Server neu starten. Auf der Seite des Plugins steht danach die Kennung der Karte (**GPU UUID**). Dann **Docker → Container hinzufügen**, **Erweiterte Ansicht** einschalten und eintragen:

| Feld | Eintragen |
| --- | --- |
| Name | `triton` |
| Repository | `nvcr.io/nvidia/tritonserver:26.11-py3` (neuere Versionen auf [NGC](https://catalog.ngc.nvidia.com/orgs/nvidia/containers/tritonserver)) |
| Netzwerktyp | `Bridge` |
| Zusätzliche Parameter | `--runtime=nvidia` |
| Post Arguments | `tritonserver --model-repository=/models` |

Dazu: **Port** Container `8000`, Host `8000`. **Pfad** Container `/models`, Host `/mnt/user/appdata/triton`. **Variable** `NVIDIA_VISIBLE_DEVICES` mit der GPU UUID aus dem Plugin. **Variable** `NVIDIA_DRIVER_CAPABILITIES` mit `compute,utility`. Dann **Anwenden**. Das Image ist mehrere GB groß, der erste Download dauert entsprechend.

**Schritt 3: In Little Sister umstellen.** KI-Seite → **Erweiterte Einstellungen** → **Auf einem KI-Server im Netzwerk**. Als Adresse `http://<IP des Unraid-Servers>:8000` und als Modellname `yolox_s` eintragen, dann **Übernehmen**. Oben steht danach „Bereit auf dem KI-Server …“. Mit **Testen** prüfen, ob die Erkennung ankommt. Zurück geht es mit **In Little Sister (empfohlen)**, das zuvor gewählte Modell bleibt dabei erhalten.

<details>
<summary>Der Status zeigt „Der KI-Server ist nicht erreichbar“</summary>

Im Docker-Reiter nachsehen, ob der Container läuft. Steht dort „Restarting“, beim Container auf das Symbol und dann **Logs** klicken. Die häufigste Meldung ist `no valid model file found`: dann liegt `model.onnx` nicht im Ordner `1` (Schritt 1). Läuft der Container, Adresse und Port in Little Sister prüfen. Da Little Sister im Netzwerktyp „Host“ läuft, geht auf demselben Server auch `http://127.0.0.1:8000`.

</details>

<details>
<summary>Der Status zeigt „Der KI-Server kennt dieses Modell nicht“</summary>

Der Modellname in Little Sister muss genau dem Ordnernamen aus Schritt 1 entsprechen (beim OpenVINO Model Server dem Wert hinter `--model_name`), also z. B. `yolox_s` mit Unterstrich.

</details>

<details>
<summary>Welche Technik steckt hinter dem KI-Server?</summary>

Little Sister fragt beim Start `GET /v2/models/<Name>` ab und erkennt an Ein- und Ausgängen, ob es ein D-FINE- oder YOLOX-Modell ist. Danach schickt es jedes Bild per `POST /v2/models/<Name>/infer` als Binärdaten (Erweiterung `binary_data`) statt als JSON-Zahlenliste. Bildvorbereitung und Auswertung der Rahmen macht Little Sister selbst, der Server rechnet nur das Modell. Triton übernimmt die Einstellungen für ONNX-Modelle selbst, eine `config.pbtxt` ist nicht nötig. Weitere Server mit KServe V2 (z. B. KServe, Seldon) sollten ebenfalls gehen, sind aber ungetestet.

</details>

### Kamera-Konfiguration exportieren und importieren

Admins sichern Kameras unter **Einstellungen → Kameras → Export/Import** mit **Alle Kameras exportieren** als JSON (oder einzeln beim Bearbeiten im Reiter **Verwalten**) und spielen sie dort über **Datei auswählen** wieder ein. Enthalten sind alle Einstellungen samt Erkennungsbereichen, aber keine Aufnahmen. Passwörter nur mit dem Schalter **Passwörter mitexportieren**, dann im **Klartext** – die Datei also wie ein Passwort behandeln. Der Import legt immer neue Kameras an (bei gleichem Namen mit „(2)“ usw.); ist eine Kamera ungültig, wird keine angelegt.

### Ablage der Aufnahmen

```
recordings/<kamera-id>/<JJJJMMTT>/<HHMMSS>.mp4   fertige Segmente (Zeiten in UTC)
recordings/<kamera-id>/<JJJJMMTT>/<HHMMSS>.jpg   Vorschaubilder des Segments
recordings/<kamera-id>/.incoming/                 Segment, das gerade geschrieben wird
recordings/<kamera-id>/.buffer/                   Zwischenspeicher für den Vorlauf
recordings/.little-sister                         Kennung des Aufnahmeordners, nicht löschen
```

Segmente sind fragmentierte MP4-Dateien und lassen sich mit jedem Player öffnen. Beim Start liest Little Sister Segmente nach diesem Schema ein, die in der Datenbank fehlen (z. B. nach einer wiederhergestellten Datenbank); danach greift der Ringspeicher wie gewohnt. Alle Aufnahmen einer Kamera löscht ein Admin unter **Einstellungen → Kameras → Bearbeiten → Verwalten → Aufnahmen löschen** (Bestätigung durch Eintippen des Kameranamens).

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
| `LittleSister__Live__RtspPort` | `18554` | interner RTSP-Restream von go2rtc für „Nur eine Verbindung zur Kamera“, nur auf 127.0.0.1 |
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
