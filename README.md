<div align="center">

<img src="Orion/Assets/orion-logo.png" alt="DoublOne Orion logo" width="128" height="128">

# DoublOne Orion for Windows

*(formerly Orion for Windows by Kagi)*

A dual-engine web browser for Windows, built on WebKit and Chromium.<br>
*Fast, calm, keyboard-first browsing — maintained by DoublOne Studios.*

</div>
<br>

<div align="center">

[![License: Apache 2.0](https://img.shields.io/badge/License-Apache%202.0-B84A62?style=flat&labelColor=5E192A)](LICENSE)
[![Platform: Windows 10 and 11, x64](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20x64-B84A62?style=flat&labelColor=5E192A&logo=windows&logoColor=white)](#requirements)
[![Release](https://img.shields.io/github/v/release/DoublOne-Studios/orion-windows?include_prereleases&label=Release&color=B84A62&labelColor=5E192A&style=flat&logo=github)](https://github.com/DoublOne-Studios/orion-windows/releases)
[![Downloads](https://img.shields.io/github/downloads/DoublOne-Studios/orion-windows/total?label=Downloads&color=B84A62&labelColor=5E192A&style=flat&logo=github)](https://github.com/DoublOne-Studios/orion-windows/releases)
[![GitHub Stars](https://img.shields.io/github/stars/DoublOne-Studios/orion-windows?label=Stars&color=B84A62&labelColor=5E192A&style=flat&logo=github)](https://github.com/DoublOne-Studios/orion-windows/stargazers)

[![.NET 10](https://img.shields.io/badge/.NET%2010-512BD4?style=flat&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![WinUI 3](https://img.shields.io/badge/WinUI%203-0078D4?style=flat&logo=windows&logoColor=white)](https://learn.microsoft.com/windows/apps/winui/winui3/)
[![C++](https://img.shields.io/badge/C%2B%2B-00599C?style=flat&logo=cplusplus&logoColor=white)](https://isocpp.org/)
[![Chromium CEF](https://img.shields.io/badge/Chromium%20(CEF)-4285F4?style=flat&logo=googlechrome&logoColor=white)](https://bitbucket.org/chromiumembedded/cef)
[![WebKit](https://img.shields.io/badge/WebKit-0066CC?style=flat&logo=safari&logoColor=white)](https://webkit.org/)
[![CodeRabbit](https://img.shields.io/badge/CodeRabbit-FF570A?style=flat&logo=coderabbit&logoColor=white)](https://coderabbit.ai/)

</div>

<div align="center">

[**Releases**](https://github.com/DoublOne-Studios/orion-windows/releases) ·
[**Discussions**](https://github.com/DoublOne-Studios/orion-windows/discussions) ·
[**Report an issue**](https://github.com/DoublOne-Studios/orion-windows/issues) ·
[**Contributing**](CONTRIBUTING.md) ·
[**Security**](SECURITY.md)

</div>

---

## Status

> [!NOTE]
> This is the official Orion for Windows, maintained by DoublOne Studios.
> It is **beta / pre-release software** (`0.6.0-beta.1` and newer): core
> browsing features work, and several features expected of a production browser
> are still missing or in progress. Release builds are published on
> [GitHub Releases](https://github.com/DoublOne-Studios/orion-windows/releases).
> Share feedback and roadmap ideas on
> [GitHub Discussions](https://github.com/DoublOne-Studios/orion-windows/discussions).

## Contents

- [About](#about)
- [Architecture](#architecture)
- [Engine support](#engine-support)
- [Browser features](#browser-features)
- [Building from source](#building-from-source)
- [Project layout](#project-layout)
- [Getting help](#getting-help)
- [License and trademarks](#license-and-trademarks)
- [Credits](#credits)

## About

Orion was created by Kagi Inc. In October 2026, Kagi decided to make Orion for
Windows and Linux open source and to hand stewardship of both to DoublOne
Studios, which now develops and maintains them independently. Read the
announcement: [doubl.one/orion](https://doubl.one/orion).

Orion for macOS and iOS continues to be developed by Kagi and is not part of
this project.

## Architecture

Orion runs on two interchangeable engines, **WebKit** and **CEF
(Chromium/Blink)**, chosen at runtime rather than at build time. A native
WinUI 3 interface sits on a cross-platform core shared with Orion for Linux.

```
┌─────────────────────────────────────────┐
│  Orion (C# / WinUI 3)                   │
│  MainWindow, ViewModels, Models         │
│  Tab management, UI, MVVM               │
└──────────────┬──────────────────────────┘
               │ P/Invoke (OrionBackend.dll only)
               ▼
┌─────────────────────────────────────────┐
│  OrionBackend.dll (C++, engine-free)    │
│  exports.cpp + engine_loader            │
│  + orion-linux core module (static)     │
└──────┬───────────────────┬──────────────┘
       │ LoadBrowserEngine │ (exactly one per process)
       ▼                   ▼
┌──────────────────┐ ┌──────────────────┐
│ OrionEngineWK.dll│ │ OrionEngineB.dll │
│ WebKit 2 (vcpkg) │ │ CEF (Blink)      │
└──────────────────┘ └──────────────────┘
```

| Layer | Location | Responsibility |
|---|---|---|
| Frontend | `Orion/` | C# and WinUI 3. Windows, tabs, settings, library and dialogs, using MVVM with [CommunityToolkit.Mvvm](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/mvvm/). Reaches native code only through P/Invoke into `OrionBackend.dll`. |
| Backend | `OrionBackend/` | C++. An engine-free facade DLL that links the core statically and loads exactly one engine plugin at runtime from `engines\webkit\` or `engines\blink\`. |
| Core | `external/orion-gtk` | Cross-platform C++ shared with Orion for Linux. Owns the database, settings, profiles, history, bookmarks, passwords, reading list, sync and the WebExtensions runtime. |

**Design principles**

- **Runtime engine selection.** Every build produces one `Orion.exe`, the
  facade and the engine plugins. The engine comes from `--engine=webkit|blink`
  or the profile's engine setting. One process runs one engine; a change takes
  effect on relaunch.
- **A strict engine seam.** Engine plugins never link the core. The facade
  hands each plugin a versioned `HostServices` function table, so any new core
  symbol used from engine code fails to link.
- **One process per profile.** Each profile's process owns its database and
  serves requests from other `Orion.exe` launches over a named pipe. The core
  stays profile-agnostic for Linux, where everything runs in one process.
- **A shared run loop.** The core's libuv event loop is pumped on the WinUI
  thread by a watcher that waits on the core's wakeup event, and on CEF's under
  Blink.
- **Generated interop.** `OrionCodeGen` generates the C# and C++ wire structs
  from the core's data definitions.

## Engine support

Most features work on both engines. These are the differences.

| Capability | Blink (CEF) | WebKit |
|---|---|---|
| Buildable from this repository | Yes | No, see [known build issues](#known-build-issues) |
| Web extensions | Chrome extensions, experimental, off by default | Partial |
| Web notifications (Windows toasts) | No | Yes |
| Camera, microphone and screen-share prompts | Yes | No |
| Printing | Yes, with the Windows print dialog | No |
| Developer tools | Chromium DevTools | Web Inspector |
| JavaScript dialogs (`alert`, `confirm`, `prompt`) | CEF's built-in dialogs, not yet styled to match the app | Yes |

## Browser features

### Implemented

| Area | Highlights |
|---|---|
| Tabs and windows | Sidebar layout (default), Spaces with their own color and icon, 4×2 favorite tiles, pinned tabs, tab tree and groups, previews, tab overview, recently closed, private windows, Focus Mode, fullscreen |
| Command Bar | `Ctrl+T` / `Ctrl+K` quick launcher searching open tabs, history, bookmarks, and browser actions |
| Profiles | Separate data per profile, launch shortcuts, snapshots, one process per profile |
| Navigation | Two-tone address pill, search engine picked on first launch, page zoom, Start Page (`orion://newtab`), per-site user agent, custom error pages, PDF viewing |
| History and bookmarks | History library with search, bookmark tree, favourites, folders |
| Reading list | Add, mark read, library and sidebar |
| Downloads | Download manager with progress, cancel, restart and history |
| Passwords | Password manager, save prompts, autofill, CSV import, encrypted with Windows DPAPI |
| Web platform | Find in page, authentication prompts, popup blocking, context menus |
| Appearance | Light, dark, system and High Contrast themes, bundled Phosphor icons, rounded page frame, layout picker (Sidebar / Top tabs), Settings search |
| Privacy | Ad and tracker blocking, third-party cookie blocking, automatic cookie deletion, tracker removal from links, HTTPS upgrades, Reset Orion, profile data export and import |
| Updates | Installs made with the installer update in the background from GitHub Releases |

<details>
<summary><strong>Full list of implemented features</strong></summary>

<br>

**Tabs and windows**
- Multiple windows, each with its own tab group
- Open, close, reorder and drag tabs; flows (pages you open from a tab line up under it) and tab groups
- Pinned tabs (persisted per profile)
- Tab hover previews and tab thumbnails
- Tab overview (all-tabs grid)
- Recently closed tabs and windows; reopen last closed; tab close undo and redo
- Shared pinned tabs across windows
- Fullscreen mode (with optional always-show-toolbar)
- Private windows and Focus Mode
- Window size and position remembered per profile

**Profiles**
- Multiple profiles, each with its own data and engine data directory
- Create, rename, recolor and re-icon profiles in Settings
- Per-profile keyboard shortcut to launch
- Profile snapshots (take and restore)
- Per-profile single-instance process model

**Navigation**
- Load, reload, reload bypassing cache, back, forward
- Address-bar navigation with a configurable search engine; a new profile picks one on first launch
- Page zoom (keyboard, menu and per-site menu)
- Opens links sent by other apps, and can be set as the default browser
- Custom and per-site user agent
- Minimum font size, JavaScript on or off
- Custom error pages (DNS, SSL, timeout and others)
- PDF viewing (engine built-in viewer)

**History**
- Visit recording and history menu grouped by day
- History library with search and per-entry and bulk delete
- Clear all history

**Bookmarks**
- Bookmark tree with folders (create, rename, move, delete)
- Bookmarks bar sites as favourites, in the sidebar or next to Top tabs (toggle)
- Bookmarks bar under the Top tabs address bar (toggle, off by default)
- Add bookmark and folder from the current page
- Recently bookmarked menu

**Reading list**
- Add pages, mark read or unread, delete
- Reading list library and sidebar

**Downloads**
- Download manager page (`orion://downloads`) with progress
- Cancel and restart downloads
- Download history and delete
- Configurable download folder and "ask where to save"

**Passwords and autofill**
- Password manager UI in Settings (view, search, edit, delete)
- Save-password prompt on form submit
- Autofill of saved credentials into focused fields
- "Never save for this site"
- Import passwords from CSV
- Credentials encrypted with Windows DPAPI

**Chrome extensions (Blink only, experimental)**
- Off until you turn them on in Settings > Extensions
- Install from the Chrome Web Store, manage them in `chrome://extensions`
- Toolbar buttons and popups

**Web extensions (WebKit only, partial)**
- Install `.xpi` and `.crx` packages and a popular-extensions catalog
- Enable, disable, uninstall
- `browser.storage`, `browser.alarms`, `browser.i18n`, `browser.notifications`

**Web platform**
- Find in page (find bar, next and previous)
- Printing with the Windows print dialog (Blink only)
- Developer tools (Chromium DevTools on Blink, Web Inspector on WebKit)
- HTTP basic and digest authentication prompts
- Popup blocking
- Context menus (page, link, image, media) with copy, open and save actions
- Camera, microphone and screen-share permission prompts (Blink only)
- Web notifications (WebKit only, Windows toast integration)

**Appearance and settings**
- Light, dark and system-following appearance
- Defaults for all websites (pop-ups, camera, microphone, screen sharing,
  JavaScript, user agent)
- Settings categories: General, Appearance, Browsing, Tabs, Search, Privacy,
  Passwords, Websites, Extensions, Profiles, Shortcuts, Sync, Advanced
- Customizable toolbar
- Keyboard shortcut editor (record, conflict check, reset)

**Privacy and data**
- Ads and trackers blocked with the EasyList and EasyPrivacy lists, with a
  switch to turn it off (Blink only)
- Third-party cookies: always blocked in private windows, optional elsewhere
  (Blink only)
- Cookies deleted on quit or after a day, week or month (Blink only)
- Tracking parameters removed from links, in private windows or everywhere
  (Blink only)
- HTTPS tried first, with a switch to turn it off (Blink only)
- Camera, microphone and screen-share choices remembered per site
- Reset Orion: deletes the history, bookmarks, cookies, cache, passwords,
  settings and other data you pick, for the current profile
- Profile data export and import (folder-based)

**Updates**
- Installs made with the Velopack installer check GitHub Releases and update
  in the background, controlled by the "Keep Orion up to date automatically"
  setting

</details>

### Not yet implemented

These are features a user would expect from a production browser that are
missing or only stubbed today. Many appear in the menu bar as disabled items.

| Area | Missing or partial |
|---|---|
| Browsing modes | Guest windows |
| Page tools | Printing on WebKit; spell-check; translation; screenshots; picture-in-picture control; reader view; installing sites as apps; notes, page tweaks, QR codes, page summaries |
| Import and export | Bookmark export and HTML import; password export to CSV (import works); "Export as PDF" |
| Address bar | Search suggestions and autocomplete (settings exist, the address bar does not fetch suggestions) |
| Privacy | Hiding the empty space blocked ads leave; blocking ads in YouTube videos; ad blocking per site; per-site cookie, tracking and JavaScript controls; a list of saved site permissions |
| Permissions | Geolocation prompts; camera, microphone and screen-share prompts on WebKit |
| Tabs and windows | Mute tab, duplicate, suspend, move to new window, merge windows, close-window menu items, Low Power Mode |
| Sync | Cross-device cloud sync (local folder export and import works) |
| Developer tools | WebDriver and WebDriver BiDi automation (design document only); standalone console, network and storage panels, inspect element, responsive design mode |
| Other | App-styled JavaScript dialogs and the leave-site prompt on Blink; update notifications; deleting a profile from the menu; dictation and macOS-style text services |

### Web extension limitations

On Blink, Orion runs Chrome extensions with Chromium's own extension system:

- Experimental and off by default. Turning it on or off takes a restart.
- Chrome extensions only, no Firefox add-ons.
- An extension's button shows its popup, but no badge. An extension that only
  gets access to a page when its button is pressed (`activeTab`) doesn't get it.
- An extension that works with the tab it has just opened loses track of it,
  because Orion moves the page into a tab of its own.
- No installs in private windows.

On WebKit, which cannot currently be built from this repository, support is
partial:

- No content-script injection (manifest `content_scripts` is not applied).
- No extension background pages or popup windows.
- No extension toolbar buttons or badges.
- `browser.tabs`, `browser.windows`, `browser.webNavigation`,
  `browser.webRequest`, `browser.contextMenus` and `browser.browserAction`
  are dispatch stubs that do not settle.
- `browser.runtime` messaging (ports, `sendMessage`) is not implemented.
- A WebKit engine gap blocks loading custom-scheme URLs on Windows, so
  extension pages may not load until it is fixed in the pinned WebKit.

## Building from source

These steps need no access to Kagi infrastructure. They produce a Blink (CEF)
build.

### Requirements

| Requirement | Details |
|---|---|
| Operating system | Windows 10 (1809 or later) or Windows 11, x64 |
| Visual Studio 2026 | Workloads and components from `.vsconfig`, including the .NET SDK and the C++ clang-cl toolset. `install_dev_tools.bat` installs them. |
| Rust | Optional, for the ad blocker. Install it with [rustup](https://rustup.rs). Without it Orion builds, but can't block ads. |
| Git | To clone this repository and its dependencies |
| Network access | The first build downloads CEF and builds about 20 dependencies from source |

Python is not required separately: the build scripts use the bundled `bin\uv.exe`.

### Known build issues

> [!IMPORTANT]
> - **WebKit cannot be built.** The pinned WebKit lives only in Kagi's private
>   `kagisearch/webkit` fork and Kagi's Google Cloud bucket
>   (`gs://kagi-orion-windows-artifacts`). Set `ORION_NO_WEBKIT=1` to build
>   without it, as shown below. Without that variable the build tries to
>   download WebKit from the bucket and fails.
> - **Submodules are not pinned.** `.gitmodules` lists `external/orion-gtk` and
>   `external/vcpkg`, but no submodule commits are recorded, so
>   `git submodule update` checks out nothing. Clone both by hand (step 2).
> - **No CEF version is committed.** `vendor/` is not tracked, so choose a CEF
>   build once with `cef.py.cmd` (step 3).
> - `install_dev_tools.bat` still installs gcloud and suggests checking Kagi's
>   bucket. You can ignore both.

### Step 1: Install development tools

Run `install_dev_tools.bat`. It installs or updates Visual Studio 2026
Community with the workloads in `.vsconfig`.

### Step 2: Get the shared core and vcpkg

The shared core comes from Orion for Linux (`orion-linux`).

```bat
git clone https://github.com/kagisearch/orion-linux external\orion-gtk
git clone https://github.com/microsoft/vcpkg external\vcpkg
git -C external\vcpkg checkout 071f676f662b8d36a2f1762c63516e60b99d375b
```

The vcpkg commit is the baseline in `vcpkg-configuration.json`. orion-linux has
no pinned commit; this repository is known to build against commit `3f041d9`
("Public release").

### Step 3: Configure and build

Turn on the Blink-only build, then open a new terminal so the variable applies:

```bat
setx ORION_NO_WEBKIT 1
```

Then fetch CEF, install the dependencies, configure the core and build:

```bat
cef.py.cmd switch official stable
vcpkg.cmd install --x-no-default-features
update_core_module.bat
ci\build_debug.cmd
```

The first run builds the dependencies from source and takes a while. The app
is written to:

```
Orion\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\Orion.exe
```

You can also open `Orion.slnx` in Visual Studio (started after `setx`) and
build there.

### Other commands

| Command | Purpose |
|---|---|
| `ci\build_release.cmd` | Release build of the whole solution |
| `ci\unittest.cmd` | Run the C# unit tests |
| `publish.bat` | Self-contained release folder and zip in `publish\` |
| `scripts\release_velopack.py.cmd` | Release build plus installer (`Setup.exe`) and update packages in `publish\velopack\`; `--upload` creates a draft GitHub release |

[CLAUDE.md](CLAUDE.md) documents the build system, architecture and code style
in detail.

## Project layout

| Directory | Contents |
|---|---|
| `Orion/` | C# WinUI 3 application |
| `OrionBackend/` | C++ facade DLL and the two engine plugins |
| `OrionCodeGen/` | Generator for the C# and C++ interop structs |
| `OrionCoreGen/`, `OrionCefSetup/` | Build steps for the core module and CEF |
| `OrionPackage/` | MSIX packaging for the Microsoft Store |
| `UnitTest/` | C# unit tests (xUnit v3) |
| `ci/`, `scripts/` | Command-line build, test and release scripts |
| `ports/`, `triplets/` | vcpkg overlay ports and triplet |
| `docs/`, `docs_ai/` | Design notes and internals |

## Getting help

| Topic | Where to go |
|---|---|
| Bugs and feature requests | [GitHub Issues](https://github.com/DoublOne-Studios/orion-windows/issues) |
| Contributing code | [CONTRIBUTING.md](CONTRIBUTING.md) |
| Security vulnerabilities | [SECURITY.md](SECURITY.md). Never in public issues. |
| Kagi accounts, billing, Kagi Search, Orion+, Orion for macOS and iOS | Kagi support at [help.kagi.com](https://help.kagi.com/) |

## License and trademarks

The code is licensed under the [Apache License 2.0](LICENSE). Bundled
third-party components keep their own licenses.

Copyright notices from Kagi Inc. are preserved. Modifications are by DoublOne
Studios and contributors.

"Orion" and the Orion logo are trademarks of Kagi Inc.

## Credits

- **Kagi Inc.**, for creating Orion and making it open source.
- **[WebKit](https://webkit.org/)**, the
  **[Chromium Embedded Framework](https://github.com/chromiumembedded/cef)**
  and **Chromium**, the engines Orion runs on.
- **[adblock-rust](https://github.com/brave/adblock-rust)** by Brave (MPL-2.0),
  which does the ad blocking, and the authors of
  **[EasyList and EasyPrivacy](https://easylist.to/)**.
- The other open-source projects Orion builds on, including libuv, SQLite,
  curl, LibreSSL, vcpkg and the Windows App SDK.
