<p align="center"><img src="assets/NotchIsland.svg" width="96" height="96" alt="Notch Island app icon: a black notch hanging from the top of a sea-blue tile, with ripples spreading out under it"></p>

# Notch Island for Windows: Dynamic Island and MacBook notch for Windows 10 and 11

**A free, open-source Dynamic Island and notch app for Windows 10 and Windows 11.** A free alternative to OpenPixel
and Notch Pixel, under the MIT license, with no account, no telemetry and no paid tier.

[![GitHub stars](https://img.shields.io/github/stars/RavanaYogan/notch-island-windows?style=flat)](https://github.com/RavanaYogan/notch-island-windows/stargazers)
[![Latest release](https://img.shields.io/github/v/release/RavanaYogan/notch-island-windows)](https://github.com/RavanaYogan/notch-island-windows/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/RavanaYogan/notch-island-windows/total)](https://github.com/RavanaYogan/notch-island-windows/releases)
[![CI](https://github.com/RavanaYogan/notch-island-windows/actions/workflows/ci.yml/badge.svg)](https://github.com/RavanaYogan/notch-island-windows/actions/workflows/ci.yml)
[![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%26%2011-0078d4)](#requirements)
[![x64, ARM64, x86](https://img.shields.io/badge/x64%20%7C%20ARM64%20%7C%20x86-supported-2ea44f)](#install)
[![License: MIT](https://img.shields.io/badge/license-MIT-green)](LICENSE)

A small black notch sits at the top centre of the screen and shows the time. Move the pointer over it and it opens
into a panel with your media, notifications, clipboard history and a control centre. Volume, brightness, charging
and headphone changes show up as small live pills, like the iPhone's Dynamic Island and the MacBook notch.

This is the Windows version of [Notch Island for Linux](https://github.com/RavanaYogan/notch-island), a GNOME Shell
extension. It is written from scratch in C# and WPF.

> **On Linux?** Get **[Notch Island for Linux](https://github.com/RavanaYogan/notch-island)** for GNOME Shell 46 to 51
> ([website](https://ravanayogan.github.io/notch-island/)). More about this Windows app on the
> [project page](https://ravanayogan.github.io/projects/#notch-island-windows).

<p align="center">
  <img src="docs/notch-island-demo.webp" width="720" alt="Notch Island demo: the notch opens into Home, the music player, clipboard history, the control centre and the Appearance options, then shows a notification, a charging pill, an earbuds pop-up and an update notice">
</p>

Done by Malan Amirtha Yogan

## Quick install

1. Download the zip from the [latest release](https://github.com/RavanaYogan/notch-island-windows/releases/latest):
   `win-x64` for most PCs, `win-arm64` for Snapdragon and other ARM laptops, `win-x86` for 32-bit Windows 10.
2. Extract it and run `NotchIsland.exe`. No installer and no .NET install needed.

Details in [Install](#install). If Notch Island makes your desktop nicer, please
**[star the repo](https://github.com/RavanaYogan/notch-island-windows)**: it helps other Windows users find it.

## Contents

- [Features](#features)
- [Looking for an alternative to OpenPixel or Notch Pixel?](#looking-for-an-alternative-to-openpixel-or-notch-pixel)
- [Requirements](#requirements)
- [Install](#install)
- [Build and run](#build-and-run)
- [Settings and files](#settings-and-files)
- [Privacy](#privacy)
- [Project layout](#project-layout)
- [License](#license)
- [More from Ravana Yogan](#more-from-ravana-yogan)

## Features

**Resting notch**
- Shows the time in the middle of the notch.
- Over a full-screen video it shrinks to a thin strip at the top edge while media plays; hover over the strip to
  open it. Over other full-screen apps and games it hides.
- With **Thin strip** on in Appearance, it always rests as that thin strip, so it never covers the middle of a
  window's title bar, and opens when you hover over it. Pop-ups, volume and brightness still show in full.

**Home**
- The notch opens here on hover: a large clock and the date, your AI agent sessions and AI usage (when set up),
  CPU and memory bars with the network speed, and your two latest notifications. While music or a video plays, it
  opens on the music card instead.

**Header**
- The tabs on the left; the operating-mode button (ASUS laptops) and the battery on the right. The time shows on
  the closed notch and on Home's large clock only. The battery shows its percentage and fills to the level: green with a bolt while
  charging, red at 20% and under.

**Operating modes** (ASUS laptops)
- When you switch between Windows, Silent, Performance and Turbo in Armoury Crate or with Fn+F5, the notch pops up
  at once with the mode's icon in its colour, its name and what it does (for example "Turbo mode · Full power,
  loudest fans").
- A mode is kept for the charger and one for the battery; plugging in or out switches between them, and the
  pop-up shows the new one.
- Works without admin rights, through the ASUS ACPI driver and Armoury Crate's saved modes. On other PCs nothing
  shows.

**AI agent sessions** (optional, off by default)
- Each running session gets a dot: blue and pulsing while it works, orange when it needs you, green when idle.
- The closed notch shows a dot when any session is working or waiting for you.
- A session that starts waiting for you, or finishes its work, pops a short alert.
- Set `agentSessions` in the settings to the folder where your AI coding agent keeps one small JSON state file per
  running session (`pid`, `status`, `name`, `cwd`). The files are only read on this PC; nothing is sent anywhere.

**Media**
- Shows the current track from any app that reports to Windows' media controls: cover art, title, artist and a seek bar.
- Play/pause, previous, next and loop buttons.
- Click the cover to go to where it plays: the browser tab with the video (picked even when another tab is in
  front), or the music app.
- Optional animated visualiser (wave, bars, pixels or dots) and particle backdrop.
- A compact media pill appears in the notch while something is playing.
- When more than one player has something on (a video in the browser and a song in a music app, or two browser
  windows), a row of chips above the card switches between them. A dot marks a player that plays behind the one shown.

**Notifications**
- Lists Windows notifications with each app's icon.
- A new notification pops the notch open for five seconds, showing the app icon, title and text.
- Swipe a notification right to open it, or left to dismiss it (mouse, touch or a two-finger touchpad swipe).
- Dismiss one, or clear all.
- The list scrolls with the wheel, the touchpad or touch and draws no scrollbar; while more wait below, its bottom
  edge fades into the panel.

**Clipboard**
- Keeps your last 40 copied items (text, links, images, files and snippets of code or commands) in memory, so you
  can copy them again.
- Each item is a small card in a scrolling row, with a coloured header showing its type and when you copied it.
- Filters: All, Text, Links, Images, Files and Snippets.

**Web**
- Apps: the Spotify desktop app starts from here, or comes to the front when it is already running. When it is not
  installed, the tile opens its download page.
- Tiles for YT Music, YouTube and Spotify open each site in Brave as its own app window, already signed in. Without
  Brave, they open in your default browser.
- Add any site by its address, and right-click a tile to remove it.
- Logos are drawn by the app. Nothing is downloaded.

**Control centre**

Win+A opens this instead of Windows' quick settings. You can turn that off in the settings.
- Tiles: Wi-Fi, Bluetooth, night light, studio effects, accessibility, energy saver, live captions, nearby sharing,
  cast, project, airplane mode and mobile hotspot.
- The pencil button lets you drag the tiles into your own order. Reset puts them back.
- Right-click a tile, or click its arrow, to open a list:
  - Wi-Fi networks
  - paired Bluetooth devices (headphones and speakers connect from there)
  - sound outputs
  - display modes
  - accessibility tools
- Thin upright brightness and volume bars beside the tiles and a sound output picker.
- A dark and light mode switch.
- A power button whose menu holds lock, sleep, restart and shut down. Restart and shut down ask for a second tap.

**Appearance** (palette icon)

Each choice is shown as a picture to click and is saved at once:
- Shape: a notch that hangs from the screen's top edge, or an island floating just under it.
- Thin strip: an on/off switch. On, the resting notch is a thin strip along the top edge that opens when you hover
  over it.
- Progress bar: how the music card shows how far the song has played. Wave, Pixels, Comet, Song shape, Simple or
  Hearts.
- Background: the cover's colours behind the music card, or the plain surface.
- Visualizer: pixels or bars beside the artwork on the media pill.
- Pop-up animation: how a notification arrives in the notch. Smooth, Slide, Pop or Bounce; each option plays its
  animation as a preview.
- Closed notch: what the resting notch shows for unread notifications. The number, the newest app's icon, or nothing.
- App icons: an on/off switch for the app's icon on pop-ups and in the notification lists.
- Dynamic pop-ups: an on/off switch that lets a pop-up grow to fit the whole message, over up to four lines, instead
  of one short line.
- Start with Windows: an on/off switch that opens the notch when you sign in. The tray menu has the same option.
- Check for updates: on by default. About once a day the app asks GitHub for the latest release. When it is newer,
  the notch shows "Update 2.3.0 available" with an **Update** button. Press it and the notch downloads the zip for
  your PC, checks it against the SHA-256 that GitHub lists for that file, installs it over the old folder and
  restarts as the new version, all in a few seconds and without opening the browser. Your settings are kept. If the
  app's folder cannot be written to, or the update fails, the button is **Get it** and opens the release page
  instead. The pop-up stays while the pointer is on it.

**App switcher** (beside the control centre's icon)
- Scroll over it to step through your open apps, front to back. Each one comes to the front as it comes up, with
  its icon in the button and its title in the header.
- Click it to go back to the previous app, like a quick Alt+Tab.

**Live pills**
- The notch shows volume, brightness, charger and headphone changes in place of Windows' own popups.

**AI usage** (optional, off by default)
- Shows how much of an AI subscription's session and weekly limits you have used, with a bar for each and the date
  and time it resets under it (for example `05 Dec, 2:30 PM`). The bar turns orange from 80% and red from 95%.
- Only appears once you set a usage address in the settings.

## Looking for an alternative to OpenPixel or Notch Pixel?

Notch Island gives Windows a notch like the MacBook's and the iPhone's Dynamic Island, and it is free and open
source:

- **Free and MIT-licensed:** use it, change it and share it. There is no paid tier and no licence key.
- **Private:** everything runs on your PC. No account, no telemetry, no cloud.
- **Light:** about 64 MB of memory, and it draws in software so it works on any graphics card.
- **Runs everywhere:** Windows 10 (2004 and later) and Windows 11, on x64, ARM64 and 32-bit PCs.
- **Full-featured:** media controls with a player switch, notifications you can swipe away, clipboard history, a
  control centre that replaces Win+A, an app switcher, live volume and brightness pills, and Appearance options.

Notch Island is an independent project. It is not affiliated with, endorsed by or based on OpenPixel or Notch
Pixel; those names belong to their owners and are mentioned here only to help people find an alternative.

## Requirements

- Windows 10 version 2004 (build 19041) or later, or Windows 11
- An x64, ARM64 or 32-bit (x86) PC. Any graphics card works: the notch draws in software by default (see
  [Rendering](#rendering))
- [.NET 10 SDK](https://dotnet.microsoft.com/download), only to build it from source (release zips are self-contained)

## Install

1. Download the zip for your PC from the [latest release](https://github.com/RavanaYogan/notch-island-windows/releases/latest):
   `win-x64` for most PCs, `win-arm64` for ARM PCs (such as Snapdragon laptops), `win-x86` for 32-bit Windows 10.
2. Extract it anywhere, for example `%LOCALAPPDATA%\Programs\NotchIsland`.
3. Run `NotchIsland.exe`. No .NET install is needed.

To update, press **Update** when the notch says a newer release is out (see **Check for updates**). Or download the
newer zip and extract it over the old folder while the app is closed. Your settings stay in `%APPDATA%\notch-island`.

## Build and run

```powershell
git clone https://github.com/RavanaYogan/notch-island-windows.git
cd notch-island-windows
dotnet build NotchIsland.csproj -c Debug
.\bin\Debug\net10.0-windows10.0.19041.0\NotchIsland.exe
```

### Install as a standalone app

```powershell
dotnet publish NotchIsland.csproj -c Release -r win-x64 --self-contained true -o "$env:LOCALAPPDATA\Programs\NotchIsland"
& "$env:LOCALAPPDATA\Programs\NotchIsland\NotchIsland.exe"
```

The **Start with Windows** setting adds the installed copy to your sign-in apps.

### Render a state to an image

To check the layout without using the live notch, render a single state to a PNG file:

```powershell
NotchIsland.exe --snapshot <target> out.png [--light] [--wait <ms>]
```

`<target>` is one of: `compact`, `pill`, `alert`, `update`, `mode`, `home`, `media`, `players`, `notifications`, `clipboard`, `web`, `usage`, `appearance`, `control`, `power`, `arrange`, `island`, `wifi`,
`bluetooth`, `output`, `project` or `accessibility`.

## Settings and files

| What | Where |
| --- | --- |
| Settings | `%APPDATA%\notch-island\settings.json` |
| Web tab sites | `%APPDATA%\notch-island\sites.json` |
| Log | `%LOCALAPPDATA%\notch-island\notch-island.log` (capped at 512 KB) |

Everything else (clipboard history, notifications, media details) is kept in memory only.

### Rendering

`rendering` in the settings picks how the notch is drawn, and is read at start:

- `software` (default) works the same on every PC, including old or virtual graphics and remote desktop, and uses
  about 40% less memory. The notch is a see-through window, which Windows copies back from the graphics card on
  every frame, so drawing it on the card gains little.
- `gpu` draws with the graphics card.

## Privacy

Notch Island works entirely on your PC. It has no telemetry and no accounts. It makes two kinds of network
request. Once a day it reads the public list of its own releases from GitHub to see whether an update is out;
turn **Check for updates** off in the Appearance tab to stop it. A release is downloaded only when you press
**Update**, and only from this project's own GitHub releases. The AI usage tab is off by default and only
connects to an HTTPS address you enter yourself. See [SECURITY.md](SECURITY.md).

## Project layout

```
src/
  App.xaml(.cs)      startup, single instance, snapshot mode
  Island/            the notch window, its motion and its modes
  Views/             home, media, notifications, clipboard, web, control centre, usage
  Services/          media, audio, brightness, power, Wi-Fi, Bluetooth, notifications, clipboard, system popups
  Interop/           Win32 and Core Audio bindings (Wi-Fi profiles, sound outputs, Bluetooth audio)
  Core/              settings, springs, icons, logging
  Themes/            dark and light styles
```

## License

Free and open to everyone under the [MIT License](LICENSE). Use it, change it, share it; just keep the credit to
**RavanaYogan**.

Like it? **[Star Notch Island for Windows](https://github.com/RavanaYogan/notch-island-windows)** and
[follow @RavanaYogan](https://github.com/RavanaYogan) for new releases.

## No scraping or AI training

Please don't scrape this repository, mirror it onto directory or aggregator sites, or use its code, text or images to train AI models. The MIT license still applies to the code; this is a request, not a change to the license.

## More from Ravana Yogan

- [Notch Island for Linux](https://github.com/RavanaYogan/notch-island) - Dynamic Island-style notch for GNOME
- [YOGAN-Toolz](https://github.com/RavanaYogan/yogan-toolz) - free, self-hosted PDF, image, video and audio toolkit
- [yogan-toolz-mcp](https://github.com/RavanaYogan/yogan-toolz-mcp) - 50 local file tools for any MCP client
- [AI Email Assistant](https://github.com/RavanaYogan/email-assistant-summarizer) - CrewAI agents that triage Gmail and draft replies
- [Kumbha](https://github.com/RavanaYogan/kumbha) - offline voice assistant for Windows
- [Nyabagam](https://github.com/RavanaYogan/nyabagam) - local-first diary that answers questions about your past
- Portfolio: [ravanayogan.github.io](https://ravanayogan.github.io/)
