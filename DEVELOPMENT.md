# Starmetry – development

Starmetry is a Blazor Server app for the gaming PC. It reads Star Citizen's local gRPC telemetry
(`sc.game.telemetry.v1.GameTelemetryService`) and serves it as a web page to tablets and PCs on the LAN,
including in-game actions (from 5.0 PTU on).

For users, see [README.md](README.md).

## Build and run

Requires the .NET 10 SDK.

```
dotnet run --project src/ScTelemetrie.Web
dotnet test
```

The web page listens on `http://localhost:5090` (port from `settings.json`, see below).
On the first LAN access Windows asks whether Starmetry may use the network.

**Setup exe** – two steps:

1. Program files (Linux or WSL, `dotnet` on the PATH): `bash scripts/build.sh publish`
   → `publish/win-x64/`, a self-contained folder (no single file).
2. Setup (Windows, [Inno Setup](https://jrsoftware.org/isinfo.php) installed): `installer\build-setup.bat`
   → `publish\setup\Starmetry-Setup-<version>.exe` (script: `installer/Starmetry.iss`).

The setup installs Starmetry for the current Windows user to `%LOCALAPPDATA%\Programs\Starmetry` –
no administrator rights, no Windows service, no firewall rule. Uninstalling (Windows "Installed apps")
removes the program, the data folder and the autostart entry.

**Release files** (signed setup, checksums): `scripts/build.sh release <release-key.pem>` → `publish/release/<version>/`.
The auto-update downloads `Starmetry-Setup-<version>.exe` and `.sig` from the latest GitHub release, checks the
signature and runs the setup with `/SILENT` (progress window, no questions).
The private signing key is not part of the repository; the public key is in
`src/ScTelemetrie.Core/Update/Update.cs` (`UpdatePublicKey`).

The version number is in `Directory.Build.props`.

## Command line of the exe

| Argument | Meaning |
|---|---|
| (none) | start in the background if needed and open the browser (shortcut "Starmetry") |
| `--installed` | the same, browser on `/settings` (end of the setup) |
| `--server` | the web app in the background, without a window |
| `--console` | the web app with a console window (troubleshooting) |
| `--autostart`, `--autostart-run` | "Start with Windows" (Run entry) |

Details: `src/ScTelemetrie.Web/Setup/SetupCommand.cs`.

## Preparing Star Citizen

Starmetry never changes game files: the Star Citizen Developer Terms (§4) forbid changing game files
directly. It only reads `<channel>\USER.cfg` and the game profile
`<channel>\user\client\0\Profiles\default\attributes.xml` and shows what is still off (Settings → Basic).

- 5.0: the player turns on **Game Telemetry** and **Game Telemetry Actions** in the game under
  Options › Comms, FOIP, VR & Head Tracking. The game makes a passphrase and saves it in the profile
  (`GameTelemetryPassphrase`); Starmetry reads it from there. A key in `USER.cfg` wins over the profile.
- 4.x (LIVE/HOTFIX): the player adds `grpc.client.server.enabled = 1` and
  `grpc.client.server.address = 127.0.0.1:2942` to `USER.cfg` himself.

See `src/ScTelemetrie.Core/Channels/TelemetrySetup.cs`.

The stream only starts once the character has spawned.

## Layout

| Project | Content |
|---|---|
| `src/ScTelemetrie.Core` | channel scanner, `build_manifest.id`, `USER.cfg`, schema extractor, runtime schema, generic decoder/encoder, gRPC client without generated code, UI catalogue, network rules, install and update logic |
| `src/ScTelemetrie.Web` | Blazor Server: Live, Raw data (data, actions, channels), Settings; `TelemetryHub` as the background service; setup, update and autostart |
| `tools/ScTelemetrie.Tool` | `sct` on the command line: `channels`, `extract`, `fields`, `probe`, `actions`, `trigger`, `keygen`, `sign`, `verify` |
| `tests/ScTelemetrie.Tests` | xUnit |

The schema extractor is an independent implementation. The idea of reading the schemas from
`StarCitizen.exe` comes from [zoomphoto/Star-Citizen-Telemetry](https://github.com/zoomphoto/Star-Citizen-Telemetry).

## Runtime data

Data is kept apart from the program, in `%LOCALAPPDATA%\Starmetry` (outside Windows and in Development: next to the exe;
`STARMETRY_DATA_DIR` overrides it). On the first start of 0.22 the data of older versions is copied from
`%LOCALAPPDATA%\Programs\Starmetry`. See `src/ScTelemetrie.Core/Install/AppPaths.cs`.

| File/folder | Content |
|---|---|
| `settings.json` | settings (HTTP port 5090, HTTPS port, Star Citizen folder, token …) |
| `schemas\<channel>-<change>-<buildid>.desc` | extracted schema per build (FileDescriptorSet); a new build is extracted automatically |
| `changes\` | what a build has that is new compared to the previous build of the same channel |
| `recordings\` | recordings (see below) |
| `https.pfx`, `https-ca.crt` | certificate for HTTPS on the LAN (optional) |
| `status.json` | running version (and the previous one after an update) |
| `logs\` | setup logs of updates |
| `download\` | setup of a running update (removed on the next start) |

## Tests

`tests/ScTelemetrie.Tests/Fixtures/rsilauncher-log.txt` is a shortened RSI Launcher log used by the setup tests.

Some tests need telemetry schemas from `StarCitizen.exe` in `tests/ScTelemetrie.Tests/Fixtures/game/`.
They belong to Cloud Imperium Games and are therefore not part of this repository; without them those tests are skipped.
To run them, extract the schemas from your own installation into that folder
with the Starmetry tool (`tools/ScTelemetrie.Tool`):

```
sct extract <path>\StarCitizen.exe tests\ScTelemetrie.Tests\Fixtures\game\<name>.desc
```

Expected files (the tests check build-specific details, so they need exactly these builds):

| File | Channel | Build |
| --- | --- | --- |
| `live-13220821.desc` | LIVE 4.10 | 13220821 |
| `ptu-13248297.desc` | PTU 5.0 | 13248297 |
| `ptu-13260598.desc` | PTU | 13260598 |
| `ptu-13273298.desc` | PTU | 13273298 |

To test the extractor against a real exe and a reference schema (a FileDescriptorSet from another extractor):

```
set SCT_TEST_EXE=C:\...\PTU\Bin64\StarCitizen.exe
set SCT_TEST_REF=C:\...\reference.desc
dotnet test
```

## Recordings

On the Raw data page (only on the PC itself) the stream can be recorded: 30 s, 2 min, 10 min or until
stopped, with a note. During the recording you set markers for what happens in the game. Triggered
actions are added as markers automatically.

Location: `recordings\<yyyyMMdd-HHmmss>-<channel>\` next to the exe

| File | Content |
|---|---|
| `frames.bin` | raw bytes per frame: int64 Unix ms (LE), int32 length (LE), then the bytes (`TelemetryStreamResponse`) |
| `frames.jsonl` | one line per frame with the decoded field paths |
| `markers.jsonl` | markers with time, frame number and text |
| `meta.json` | channel, build, endpoint, note, action list, start/end, number of frames |
| `schema.desc` | the schema of the build, so the recording can be analysed on its own |

## Security

- Access only from private networks (RFC 1918, link-local, IPv6 ULA). Optionally with a token (`?token=…`, then a cookie).
- Settings, the folder browser and schema extraction only work on the PC itself (localhost).
- Dangerous actions (`v_self_destruct`, `v_eject`, `v_emergency_exit`, `v_power_set_off*`) need a confirmation.
  For that the server issues a token that is valid for 10 seconds.
- The UI is throttled to the configured rate (default 8/s); the game sends about 17/s.
- Updates are only installed with a valid signature (ECDSA P-256).

## Assumptions (still to be checked against the real game)

- Every frame is a complete state. If the game sends partial frames, merge them per part in `TelemetryHub.Apply`.
- The units of the values (m/s, m, °) are not documented.
- Port: LIVE 4.10 contains the string `127.0.0.1:2942` and the CVar `grpc.client.server.address`. PTU 5.0 uses
  `grpc.client.server.port` instead; its default value is unknown.
