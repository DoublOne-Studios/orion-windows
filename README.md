# Orion for Windows

Maintained by DoublOne Studios

## Status

- This is the official Orion for Windows, maintained by DoublOne Studios.
- There are no public release builds yet. Builds will be published on
  [GitHub Releases](https://github.com/DoublOne-Studios/orion-windows/releases).
- Orion for Windows is pre-release software. Many core browsing features work,
  and several features expected of a production browser are missing or partial.
  See [Browser features](#browser-features).

## About

Orion was created by Kagi Inc. In October 2026, Kagi decided to make Orion for
Windows and Linux open source and to hand stewardship of both to DoublOne
Studios, which now develops and maintains them independently. Read the
announcement: [doubl.one/orion](https://doubl.one/orion).

Orion for macOS and iOS continues to be developed by Kagi and is not part of
this project.

## Architecture

Orion is a Windows browser built on two interchangeable engines: **WebKit** and
**CEF (Chromium/Blink)**. The engine is chosen at runtime, not at build time. A
native WinUI 3 interface sits on a cross-platform core shared with Orion for
Linux (`orion-linux`).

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

- **`Orion/`: C# and WinUI 3 frontend.** Windows, tabs, settings, library and
  dialogs, using MVVM with
  [CommunityToolkit.Mvvm](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/mvvm/).
  It reaches native code only through P/Invoke into `OrionBackend.dll`.
- **`OrionBackend/`: C++ backend.** An engine-free facade DLL that links the
  core module statically and loads exactly one engine plugin at runtime from
  `engines\webkit\` or `engines\blink\`. Both plugins implement a common
  `BrowserEngine` interface.
- **`external/orion-gtk`: cross-platform core.** Shared with Orion for Linux.
  It owns the database, settings, profiles, history, bookmarks, passwords,
  reading list, sync and the WebExtensions runtime. It is built with CMake.

Key design points:

- **Runtime engine selection.** Every build produces one `Orion.exe`, the
  facade and the engine plugins. The engine comes from `--engine=webkit|blink`
  or the profile's engine setting. One process runs one engine; a change takes
  effect on relaunch.
- **The engine seam.** Engine plugins never link the core. The facade hands
  each plugin a versioned `HostServices` function table, so any new core symbol
  used from engine code fails to link.
- **Process model.** One browser process runs per profile. It owns that
  profile's database and serves requests from other `Orion.exe` launches over a
  named pipe. The core stays profile-agnostic for Linux, where everything runs
  in one process.
- **Run loop.** The core uses a libuv event loop, pumped on the WinUI thread by
  a watcher thread that waits on the core's wakeup event (and CEF's, under
  Blink).
- **Generated interop.** `OrionCodeGen` generates the C#/C++ wire structs from
  the core's DTO definitions.

## Browser features

The browser runs on either engine unless noted. "WebKit only" features do not
work under Blink/CEF. Builds from this repository are currently Blink-only (see
[Known build issues](#known-build-issues)), so WebKit-only features are not
available in them.

### Implemented

**Tabs and windows**
- Multiple windows, each with its own tab group
- Open, close, reorder and drag tabs; nested tab tree and tab groups
- Pinned tabs (persisted per profile)
- Tab hover previews and tab thumbnails
- Tab overview (all-tabs grid)
- Recently closed tabs and windows; reopen last closed; tab close undo and redo
- Shared pinned tabs across windows
- Fullscreen mode (with optional always-show-toolbar)

**Profiles**
- Multiple profiles, each with its own data and engine data directory
- Create, rename, recolor and re-icon profiles in Settings
- Per-profile keyboard shortcut to launch
- Profile snapshots (take and restore)
- Per-profile single-instance process model

**Navigation**
- Load, reload, reload bypassing cache, back, forward
- Address-bar navigation with a configurable search engine (default Kagi)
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
- Bookmarks bar (toggle)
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

**Web extensions (WebKit only, partial)**
- Install `.xpi` and `.crx` packages and a popular-extensions catalog
- Enable, disable, uninstall
- `browser.storage`, `browser.alarms`, `browser.i18n`, `browser.notifications`
- See [Web extension limitations](#web-extension-limitations) for what is missing

**Web platform**
- Find in page (find bar, next and previous)
- Developer tools (WebKit Web Inspector)
- HTTP basic and digest authentication prompts
- Popup blocking
- Context menus (page, link, image, media) with copy, open and save actions
- Camera, microphone and screen-share permission prompts (Blink only)
- Web notifications (WebKit only, Windows toast integration)

**Appearance and settings**
- Light, dark and system-following appearance
- Per-site settings (reader mode, JavaScript, downloads, user agent)
- Settings categories: General, Appearance, Browsing, Tabs, Search, Privacy,
  Passwords, Websites, Extensions, Profiles, Sync, Advanced
- Customizable toolbar

**Privacy and data**
- Cookie and tracking-prevention settings
- Per-site permission controls
- Profile data export and import (folder-based)

**Updates**
- Installs made with the Velopack installer check GitHub Releases and update
  in the background, controlled by the "Keep Orion up to date automatically"
  setting. No release has been published yet.

### Not yet implemented

These are features a user would expect from a production browser that are
missing or only stubbed today. Many appear in the menu bar as disabled items.

**Browsing modes**
- Private windows (the data model supports them, but the "New Private Window"
  command is disabled)
- Focus and guest windows

**Page tools**
- Page zoom (the engine primitive exists, but it is not wired to the UI)
- Printing on WebKit (printing works on Blink via the page context menu; the
  main-menu Print item is disabled)
- Spell-check and grammar checking
- Page translation
- Screenshots (page and full-page)
- Browser-level picture-in-picture control (the menu item is disabled)
- Reader mode (a per-site setting exists, but the reader view is not exposed)
- "Install site as an app" and progressive web apps
- Notes, page tweaks, QR codes, summarize page

**Import and export**
- Bookmark export (the menu command is a stub)
- Bookmark import from a bookmarks HTML file (disabled)
- Password export to CSV (the menu command is a stub; import works)
- "Export as PDF" (the dialog is a stub)

**Address bar**
- Search suggestions and autocomplete are not wired. The search settings
  expose autocomplete options, but the address bar does not fetch or show
  suggestions.

**Permissions**
- Geolocation permission prompts are not implemented.
- Camera, microphone and screen-share prompts work only on Blink.

**Tab and window management**
- Mute tab and mute other tabs
- Duplicate tab, suspend tab, move tab to new window, merge all windows
- Close window, close all windows, close tabs to the left (menu items)
- Low Power Mode (dialog only, backend not wired)

**Sync**
- Cross-device cloud sync is not functional. The Sync settings page offers
  local folder export and import of profile data, and a cross-device toggle
  that is not backed by a sync service.

**Developer tools**
- WebDriver and WebDriver BiDi automation is a design document only
  (`docs_ai/webdriver_bidi_design.md`).
- Standalone console, network and storage panels, inspect element, responsive
  design mode and menu user-agent switching are disabled. The Web Inspector
  itself is available on WebKit.

**Other**
- "Set as default browser"
- "Reset Orion" (the reset window does not perform the reset yet)
- JavaScript dialogs (`alert`, `confirm`, `prompt`) are not routed on Blink
- Manual "check for updates" and update notifications
- Profile create and delete from the menu (use Settings instead)
- Notes, dictation and macOS-style Edit menu text services

### Web extension limitations

Extensions run only on WebKit. Under Blink/CEF the extension exports exist, but
there is no scheme handler or script bridge, so extensions do not function.
Even on WebKit, support is partial:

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

These steps work without access to any Kagi infrastructure. They produce a
Blink (CEF) build.

### Known build issues

- **WebKit cannot be built.** The pinned WebKit lives only in Kagi's private
  `kagisearch/webkit` fork and Kagi's Google Cloud bucket
  (`gs://kagi-orion-windows-artifacts`). The vcpkg port has no other source, so
  set `ORION_NO_WEBKIT=1` to build without WebKit, as shown below. Without it,
  the build tries to download WebKit from the bucket and fails.
- **Submodules are not pinned.** `.gitmodules` lists `external/orion-gtk` and
  `external/vcpkg`, but the repository records no submodule commits, so
  `git submodule update` and `setup_orion_gtk_submodule.bat` check out
  nothing. Clone both by hand (step 2).
- **No CEF version is committed.** `vendor/` is not tracked, so choose a CEF
  build once with `cef.py.cmd` (step 3).
- `install_dev_tools.bat` still installs gcloud and suggests checking Kagi's
  bucket. You can ignore both.

### 1. Install development tools

Run `install_dev_tools.bat`. It installs or updates Visual Studio 2026
Community with the workloads in `.vsconfig`, including the .NET SDK.

### 2. Get the shared core and vcpkg

The shared core comes from Orion for Linux (`orion-linux`). `.gitmodules`
still points at `kagisearch/orion-linux`.

```
git clone https://github.com/kagisearch/orion-linux external\orion-gtk
git clone https://github.com/microsoft/vcpkg external\vcpkg
git -C external\vcpkg checkout 071f676f662b8d36a2f1762c63516e60b99d375b
```

The vcpkg commit is the baseline in `vcpkg-configuration.json`. orion-linux
has no pinned commit. This repository is known to build against orion-linux
commit `3f041d9` ("Public release"), the `main` of the October 2026 release.

### 3. Configure and build

```
setx ORION_NO_WEBKIT 1
```

Open a new terminal so the variable applies, then:

```
cef.py.cmd switch official stable
vcpkg.cmd install --x-no-default-features
update_core_module.bat
ci\build_debug.cmd
```

The first run builds the dependencies from source. The app is written to
`Orion\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\Orion.exe`. You can
also open `Orion.slnx` in Visual Studio (started after `setx`) and build there.

Other commands:

```
ci\build_release.cmd
ci\unittest.cmd
```

`CLAUDE.md` documents the build system, architecture and code style in detail.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Report bugs and propose changes through
[GitHub Issues](https://github.com/DoublOne-Studios/orion-windows/issues).

## Support

Report browser bugs and feature requests in this repository's
[GitHub Issues](https://github.com/DoublOne-Studios/orion-windows/issues).

Questions about Kagi accounts, billing, Kagi Search, Orion+ or Orion for macOS
and iOS go to Kagi support at [help.kagi.com](https://help.kagi.com/), not here.

## Security

See [SECURITY.md](SECURITY.md). Do not report vulnerabilities in public issues.

## License and trademarks

The code is licensed under the [Apache License 2.0](LICENSE). Bundled
third-party components keep their own licenses.

Copyright notices from Kagi Inc. are preserved. Modifications are by DoublOne
Studios and contributors.

"Orion" and the Orion logo are trademarks of Kagi Inc.

## Credits

- Kagi Inc. for creating Orion and open-sourcing it.
- [WebKit](https://webkit.org/), the
  [Chromium Embedded Framework](https://github.com/chromiumembedded/cef) and
  Chromium, and the other open-source projects Orion builds on, including
  libuv, SQLite, curl, LibreSSL, vcpkg and the Windows App SDK.
