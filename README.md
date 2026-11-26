# Starmetry

Starmetry shows live Star Citizen telemetry on a tablet next to your keyboard –
hull, shields, fuel, power – and lets you trigger in-game actions (landing gear,
lights, power, turrets …) with a tap.

It runs on your gaming PC. The tablet only needs a web browser: nothing to install
on the tablet, nothing to type – you scan a QR code.

> **Status:** No public release yet. Download links will appear under
> [Releases](https://github.com/TirolaBua/Starmetry/releases) once version 1.0 is out.

## Requirements

- Windows 10 or 11 (64-bit) with Star Citizen installed
- A tablet (Android with Chrome, or iPad with Safari) in the **same Wi-Fi / network** as the PC

## Install

1. Download `Starmetry-Setup-<version>.exe` from the
   [latest release](https://github.com/TirolaBua/Starmetry/releases/latest).
2. Double-click it. Windows asks once for administrator rights – this is needed to
   install the background service and to let the tablet through the Windows firewall.
3. **“Windows protected your PC”?** Starmetry is not signed with a paid code-signing
   certificate, so Windows SmartScreen shows “Unknown publisher”. Click
   **More info → Run anyway**.
4. Your browser opens the setup page. It finds your Star Citizen folder, turns on
   telemetry in the game settings, and shows a QR code.
5. Restart Star Citizen if it was running.

Starmetry now runs in the background and starts with Windows. Updates are installed
from the Starmetry menu – no administrator rights needed.

## Connect a tablet

1. On the PC, open the **Starmetry** icon on your desktop (or in the Start menu),
   or type `localhost:5090` in your browser.
2. Scan the QR code with the tablet's camera and open the link.
3. Optional: add the page to the tablet's home screen.

Lost the QR code? Open the **Starmetry** icon on your desktop, or type
`localhost:5090` in your browser. Any tablet that is already connected can also
show the code: tap **Connect** in the menu.

## Keep the tablet screen on

Tap the **☾** button at the top right until it shows **☀ awake**. If the screen
still turns off, set the tablet's auto-lock (screen timeout) to **Never** while you play.

## Troubleshooting

| Problem | What to do |
|---|---|
| The tablet can't open the page | Make sure tablet and PC are in the same network (not a guest Wi-Fi). Open the Starmetry icon on the PC and scan the QR code again – the PC's address may have changed. |
| “no connection to game” | Start Star Citizen. If you just installed Starmetry, restart the game once so the telemetry settings take effect. |
| “please log in” | The game is running, but no character is loaded yet. |
| A button does nothing in game | Star Citizen's telemetry interface is new; some actions are not supported by the game yet. |
| Remove Starmetry | Windows Settings → Apps → Installed apps → Starmetry → Uninstall. |

## Privacy

Starmetry only answers devices in your local network. Once an hour it asks GitHub
whether a new version is available (an anonymous request to `api.github.com`);
no game or personal data is sent anywhere.

## License notices

Starmetry uses third-party components; see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Starmetry is an unofficial fan project and is not affiliated with or endorsed by
Cloud Imperium Games. Star Citizen® is a registered trademark of Cloud Imperium Rights LLC.
