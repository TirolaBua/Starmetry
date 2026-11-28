# Starmetry

Starmetry shows live Star Citizen telemetry on a tablet next to your keyboard –
hull, shields, fuel, power – and lets you trigger in-game actions (landing gear,
lights, power, turrets …) with a tap.

It runs on your gaming PC. The tablet only needs a web browser: nothing to install
on the tablet, nothing to type – you scan a QR code.

> **Status:** Preview. Grab the newest version under
> [Releases](https://github.com/TirolaBua/Starmetry/releases). From version 0.19.1 on,
> Starmetry updates itself with one click (see [Updates](#updates)).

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
5. Your browser opens **Settings** (the ⚙ gear at the top). It finds your Star Citizen
   folder, turns on telemetry in the game settings, and shows the QR code for the tablet.
6. Restart Star Citizen if it was running.

## Start and stop

- **Start:** the **Starmetry** icon on your desktop or in the Start menu. Starmetry
  then runs in the background and your browser opens it.
- **Stop:** ⚙ Settings → Advanced → **Quit Starmetry**.
- **Start with Windows** (optional): tick **Start with Windows** in ⚙ Settings. Starmetry
  then starts when you sign in to Windows.
- Starmetry runs only once. Opening it again shows that it is already running.

## Updates

Starmetry checks for a new version when it starts and once an hour. A new version
appears as a small **⬆ badge** at the top right – on the PC and on the tablet. Tap it,
confirm, and Starmetry downloads and installs the update and restarts by itself; the
page reconnects on its own.

- Every update is signed. A package with a wrong signature is not installed.
- If a new version does not start, Starmetry goes back to the previous one.
- You can turn off the automatic check in ⚙ Settings → Updates, or check by hand with **Check now**
  (at most every 2 minutes).
- **Coming from 0.18.x or older:** run the newer `Starmetry-Setup-<version>.exe` once.

## Connect a tablet

1. On the PC, open the **Starmetry** icon and tap the **⚙** gear. The QR code is in Settings.
2. Scan it with the tablet's camera and open the link.
3. Optional: add the page to the tablet's home screen.

Lost the QR code? Open the Starmetry icon, or type `localhost:5090/settings` in your browser
on the PC. Any tablet that is already connected can also show the code: tap **⚙**.

## Keep the tablet screen on

Starmetry keeps the screen on by itself after your first tap. To check or switch it, open
**⚙ Settings** – the button at the top right shows **☀ awake** when it is on. If the screen
still turns off, set the tablet's auto-lock (screen timeout) to **Never** while you play.
The **⛶** button at the top right of every page switches to full screen.

## Troubleshooting

| Problem | What to do |
|---|---|
| The tablet can't open the page | Make sure tablet and PC are in the same network (not a guest Wi-Fi). Check that Starmetry runs (open the icon). Scan the QR code again – the PC's address may have changed. If you blocked Starmetry in the Windows firewall prompt, allow it under Windows Security → Firewall → *Allow an app through firewall*. |
| “no connection to game” | Start Star Citizen. If you just installed Starmetry, restart the game once so the telemetry settings take effect. |
| “please log in” | The game is running, but no character is loaded yet. |
| A button does nothing in game | Star Citizen's telemetry interface is new; some actions are not supported by the game yet. |
| Update Starmetry | Tap the ⬆ badge (from 0.19.1 on). Or run the newer `Starmetry-Setup-<version>.exe` – it closes the running Starmetry and keeps your settings. |
| Remove Starmetry | Windows Settings → Apps → Installed apps → Starmetry → Uninstall. This removes everything, including settings and recordings. |

## Privacy

Starmetry only answers devices in your local network. No game or personal data is
sent anywhere. The only connection to the internet is the update check: Starmetry asks
GitHub (`api.github.com`) for the newest release and downloads it when you confirm an
update. You can turn the check off in ⚙ Settings → Updates.

## License notices

Starmetry uses third-party components; see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Starmetry is an unofficial fan project and is not affiliated with or endorsed by
Cloud Imperium Games. Star Citizen® is a registered trademark of Cloud Imperium Rights LLC.
