# Starmetry

Starmetry shows live Star Citizen telemetry on a tablet next to your keyboard –
hull, shields, fuel, power – and lets you trigger in-game actions (landing gear,
lights, power, turrets …) with a tap.

It runs on your gaming PC. The tablet only needs a web browser: nothing to install
on the tablet, nothing to type – you scan a QR code.

> **Status:** Preview. Grab the newest version under
> [Releases](https://github.com/TirolaBua/Starmetry/releases). There is no automatic
> update yet – to update, run the newer setup (your settings are kept).

## Requirements

- Windows 10 or 11 (64-bit) with Star Citizen installed
- A tablet (Android with Chrome, or iPad with Safari) in the **same Wi-Fi / network** as the PC

## Install

1. Download `Starmetry-Setup-<version>.exe` from the
   [releases](https://github.com/TirolaBua/Starmetry/releases).
2. Double-click it. No administrator rights are needed – Starmetry is installed for
   your Windows user only.
3. **“Windows protected your PC”?** Starmetry is not signed with a paid code-signing
   certificate, so Windows SmartScreen may show “Unknown publisher”. Click
   **More info → Run anyway**.
4. **Windows asks whether Starmetry may use the network:** allow it for
   **private networks**. Otherwise the tablet cannot reach your PC.
5. Your browser opens the setup page. It finds your Star Citizen folder, turns on
   telemetry in the game settings, and shows a QR code.
6. Restart Star Citizen if it was running.

## Start and stop

- **Start:** the **Starmetry** icon on your desktop or in the Start menu. Starmetry
  then runs in the background and your browser opens it.
- **Stop:** Settings → **Quit Starmetry**.
- Starmetry does not start automatically with Windows – click the icon before you play.

## Connect a tablet

1. On the PC, open the **Starmetry** icon. The QR code is on the start page.
2. Scan it with the tablet's camera and open the link.
3. Optional: add the page to the tablet's home screen.

Lost the QR code? Open the Starmetry icon, or type `localhost:5090` in your browser on
the PC. Any tablet that is already connected can also show the code: tap **Connect**
in the menu.

## Keep the tablet screen on

Tap the **☾** button at the top right until it shows **☀ awake**. If the screen
still turns off, set the tablet's auto-lock (screen timeout) to **Never** while you play.
The **⛶** button switches to full screen.

## Troubleshooting

| Problem | What to do |
|---|---|
| The tablet can't open the page | Make sure tablet and PC are in the same network (not a guest Wi-Fi). Check that Starmetry runs (open the icon). Scan the QR code again – the PC's address may have changed. If you blocked Starmetry in the Windows firewall prompt, allow it under Windows Security → Firewall → *Allow an app through firewall*. |
| “no connection to game” | Start Star Citizen. If you just installed Starmetry, restart the game once so the telemetry settings take effect. |
| “please log in” | The game is running, but no character is loaded yet. |
| A button does nothing in game | Star Citizen's telemetry interface is new; some actions are not supported by the game yet. |
| Update Starmetry | Run the newer `Starmetry-Setup-<version>.exe`. It closes the running Starmetry and keeps your settings. |
| Remove Starmetry | Windows Settings → Apps → Installed apps → Starmetry → Uninstall. |

## Privacy

Starmetry only answers devices in your local network. No game or personal data is
sent anywhere.

## License notices

Starmetry uses third-party components; see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Starmetry is an unofficial fan project and is not affiliated with or endorsed by
Cloud Imperium Games. Star Citizen® is a registered trademark of Cloud Imperium Rights LLC.
