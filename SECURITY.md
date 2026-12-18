# Security

This is an overview. It will be expanded as the project grows.

## Principles

- **Local only.** Notch Island runs entirely on your PC. It has no telemetry, analytics, crash reporting, accounts or
  automatic installs. It can tell you when a newer release is out, and installs it only when you press **Update**.
- **No secrets in the repository.** Every address, credential path and header the app can use starts out empty, and
  only you can set them.
- **Least privilege.** It runs as your normal user and never asks to run as administrator. It changes only your own
  (per-user) Windows settings.

## Network

The app makes one network request by default: the **update check**.

- About once a day it reads `https://api.github.com/repos/RavanaYogan/notch-island-windows/releases/latest`, the
  public list of this project's releases. It sends no data about your PC or how you use it.
- When a newer version is out, the notch shows a pop-up with an **Update** button. Nothing is downloaded until you
  press it. Then the app downloads that release's zip for your PC from
  `https://github.com/RavanaYogan/notch-island-windows/releases/download/` (no other address is accepted) and checks
  its SHA-256 against the digest GitHub lists for that file. A download that does not match is deleted and nothing is
  installed. The new files go into the app's own folder, the old ones are kept until the new version has started,
  and a failed swap puts them back.
- Where the app's folder cannot be written to (or a release has no digest), the button opens the release page in your
  browser instead.
- Turn it off with **Check for updates** in the Appearance tab, or `"updateCheck": false` in the settings.
- Image renders made with `--snapshot` never run this check.

The only other connection is the optional **AI usage** tab:

- It is off until you enter a usage address in the settings.
- Only `https://` addresses are accepted.
- It reads the access token from a sign-in file you choose, fresh on every check.
- It never saves, logs or refreshes that token.
- Image renders made with `--snapshot` never run this check. They show sample readings instead.

The web tab does not connect to anything itself. It hands the site address to Brave, or to your default browser.

AI agent sessions are off until you set the `agentSessions` folder. Then only the `*.json` state files in that folder
are read, and only each session's name, folder, status and process id. Other files there are never opened, and
nothing is sent anywhere.

## Data on disk

| Data | Location | Notes |
| --- | --- | --- |
| Settings | `%APPDATA%\notch-island\settings.json` | Your preferences, including the control centre's tile order. No passwords. |
| Web tab sites | `%APPDATA%\notch-island\sites.json` | Names and addresses of the sites you added. |
| Log | `%LOCALAPPDATA%\notch-island\notch-island.log` | Errors and status lines. Capped at 512 KB. |

These are never written to disk:
- clipboard history
- notification text
- media details
- Wi-Fi passwords

The app only keeps them in memory while it runs. A Wi-Fi password you type is handed straight to Windows, which saves
the network as usual.

## System access

To stand in for Windows' own controls, the app uses these Windows features:

| Feature | Why |
| --- | --- |
| Low-level keyboard hook | Shows volume and brightness changes in the notch, and opens the control centre on Win+A. It only reacts to the volume keys, the Windows keys and A; it records no keystrokes. |
| Notification access | Lists and dismisses notifications. Windows asks for your permission the first time. |
| Clipboard listener | Keeps clipboard history in memory. |
| Wi-Fi, Bluetooth and radio APIs | The control centre's tiles and lists. |
| Per-user registry values | Night light, nearby sharing, dark or light mode and Start with Windows. |
| Agent session files (read only) | The AI session dots and alerts. |
| Window list | The app switcher reads the titles and icons of open windows and brings the one you pick to the front. |

You can turn off the keyboard features in the settings (`osd`, `quickSettings`).

## Reporting a vulnerability

Please don't open a public issue for a security problem. Report it privately through GitHub's
[security advisories](https://github.com/RavanaYogan/notch-island-windows/security/advisories/new) for this
repository. Include:
- what you found
- how to reproduce it
- which version or commit you used

## Supported versions

Only the latest commit on `main` gets fixes.
