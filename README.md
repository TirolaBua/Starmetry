# SC Telemetrie

Blazor-Server-App für den Spiele-PC. Sie liest die lokale gRPC-Telemetrie von Star Citizen
(`sc.game.telemetry.v1.GameTelemetryService`) und stellt sie Tablets und PCs im LAN als Webseite bereit,
einschließlich Spielaktionen (ab 5.0 PTU).

## Starten

**Fertiger Build:** `publish\win-x64\ScTelemetrie.Web.exe` starten. Dann `http://localhost:5080` am PC oder
`http://<PC-IP>:5080` am Tablet öffnen. Beim ersten LAN-Zugriff fragt die Windows-Firewall nach.

**Aus dem Quellcode** (.NET 10 SDK):

```
dotnet run --project src\ScTelemetrie.Web
dotnet test
```

**Neu veröffentlichen** (eine eigenständige exe, kein .NET nötig):

```
dotnet publish src\ScTelemetrie.Web -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish\win-x64
```

Port der Webseite: `appsettings.json` → `Urls` (Standard `http://0.0.0.0:5080`).

## Als Windows-Dienst

Einmalig in einer PowerShell **als Administrator** (vorher die von Hand gestartete App schließen):

```
powershell -ExecutionPolicy Bypass -File .\scripts\install-service.ps1
```

Das Skript erledigt folgendes:
- kopiert `publish\win-x64` nach `C:\Program Files\SC_Telemetrie`; eine vorhandene `settings.json` dort bleibt erhalten
- gibt dem eigenen Benutzer Schreibrecht auf den Ordner
- legt den Dienst `SCTelemetrie` an: Start automatisch, Konto LocalSystem, Neustart nach Absturz
- legt die Firewall-Regel TCP 5080 an (Profile Privat und Domäne)
- startet den Dienst

Ein erneuter Aufruf aktualisiert eine bestehende Installation. Entfernen: `scripts\uninstall-service.ps1`; mit `-RemoveFiles` wird auch der Ordner gelöscht.

### Neue Version einspielen (Selbst-Update)

1. Die Dateien des neuen Builds nach `C:\Program Files\SC_Telemetrie\update\` legen, mit derselben Ordnerstruktur.
2. Als Letztes `update\ready.json` schreiben, z. B. `{"version":"0.5.0"}`.
3. Der Dienst prüft alle 3 s auf diese Datei und geht dann so vor:
   - beendet einen laufenden Mitschnitt
   - benennt die laufende exe in `*.old` um und legt die neue an ihre Stelle
   - schreibt `update-result.json`
   - beendet sich mit Code 1; Windows startet ihn neu
4. Beim Neustart wird `*.old` zu `*.bak` (Rückfallversion), und `status.json` zeigt die laufende Version.

Schlägt ein Update fehl, wird `update\` in `update-failed-<Zeit>\` umbenannt. Der Fehler steht dann in `update-result.json`.

Rückfall von Hand: Dienst stoppen, `ScTelemetrie.Web.exe.bak` in `ScTelemetrie.Web.exe` umbenennen, Dienst starten.

## Star Citizen vorbereiten

In `<Kanal>\USER.cfg` (z. B. `...\StarCitizen\PTU\USER.cfg`):

```
server.game.telemetry.enabled = 1
server.game.telemetry.trigger.actions.enabled = 1
grpc.client.server.port = 2942
```

Der Stream startet erst, wenn der Charakter gespawnt ist.

## Aufbau

| Projekt | Inhalt |
|---|---|
| `src/ScTelemetrie.Core` | Kanal-Scanner, `build_manifest.id`, `USER.cfg`, Schema-Extraktor (eigene Umsetzung, Idee von [zoomphoto/Star-Citizen-Telemetry](https://github.com/zoomphoto/Star-Citizen-Telemetry)), Laufzeit-Schema, generischer Decoder/Encoder, gRPC-Client ohne generierten Code, UI-Katalog, Netzregeln |
| `src/ScTelemetrie.Web` | Blazor Server: Live, Aktionen, Kanäle, Rohdaten, Einstellungen; `TelemetryHub` als Hintergrunddienst |
| `tools/ScTelemetrie.Tool` | `sct` für die Kommandozeile: `channels`, `extract`, `fields`, `probe`, `actions`, `trigger` |
| `tests/ScTelemetrie.Tests` | xUnit; Tests mit Spiel-Schemas brauchen lokale Dateien in `Fixtures/game` (nicht im Repo, siehe `Fixtures/README.md`), sonst werden sie übersprungen |

Laufzeitdaten liegen neben der exe: `settings.json` und `schemas\<kanal>-<change>-<buildid>.desc`
(FileDescriptorSet). Bei einem neuen Build wird automatisch neu extrahiert.

Extraktor gegen ein Referenz-Schema (FileDescriptorSet aus einem anderen Extraktor) testen:

```
set SCT_TEST_EXE=C:\...\PTU\Bin64\StarCitizen.exe
set SCT_TEST_REF=C:\...\referenz.desc
dotnet test
```

## Mitschnitt

Auf der Seite **Rohdaten** (nur am PC selbst) lässt sich der Stream aufzeichnen: 30 s, 2 min, 10 min oder bis zum Stopp,
dazu eine Notiz. Während der Aufnahme setzt du Marker zu dem, was im Spiel passiert. Ausgelöste Aktionen werden
automatisch als Marker eingetragen.

Ablage: `recordings\<yyyyMMdd-HHmmss>-<Kanal>\` neben der exe

| Datei | Inhalt |
|---|---|
| `frames.bin` | Rohbytes je Frame: int64 Unix-ms (LE), int32 Länge (LE), dann die Bytes (`TelemetryStreamResponse`) |
| `frames.jsonl` | je Frame eine Zeile mit den dekodierten Feldpfaden |
| `markers.jsonl` | Marker mit Zeit, Frame-Nummer und Text |
| `meta.json` | Kanal, Build, Endpunkt, Notiz, Aktionsliste, Start/Ende, Anzahl der Frames |
| `schema.desc` | das Schema des Builds, damit der Mitschnitt für sich allein auswertbar ist |

## Sicherheit

- Zugriff nur aus privaten Netzen (RFC 1918, Link-Local, IPv6 ULA). Optional mit Token (`?token=…`, danach Cookie).
- Einstellungen, Ordner-Browser und Schema-Extraktion sind nur am PC selbst (localhost) möglich.
- Gefährliche Aktionen (`v_self_destruct`, `v_eject`, `v_emergency_exit`, `v_power_set_off*`) brauchen eine
  Bestätigung. Dafür gibt der Server ein Token aus, das 10 Sekunden gültig ist.
- Die Oberfläche wird auf die eingestellte Rate gedrosselt (Standard 8/s); das Spiel sendet etwa 17/s.

## Annahmen (noch am echten Spiel zu prüfen)

- Jeder Frame ist ein vollständiger Zustand. Falls das Spiel Teil-Frames schickt, in `TelemetryHub.Apply` pro Teil mischen.
- Einheiten der Werte (m/s, m, °) sind nicht dokumentiert.
- Port: LIVE 4.10 enthält den String `127.0.0.1:2942` und die CVar `grpc.client.server.address`. PTU 5.0 nutzt stattdessen `grpc.client.server.port`; der Standardwert dort ist unbekannt.
