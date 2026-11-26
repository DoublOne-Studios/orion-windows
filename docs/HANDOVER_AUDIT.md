# Handover audit: remaining Kagi references

Orion for Windows was developed by Kagi Inc. and open-sourced in October 2026.
This file lists references to Kagi people, infrastructure and identifiers that
are still in the code and need a code change. The README, CLAUDE.md,
CONTRIBUTING.md and SECURITY.md were already updated for the handover; the
entries below were deliberately left unchanged.

Audit date: 2026-11-26. Line numbers are as of that date.

## Build infrastructure

| File | Line | What it is | Action needed |
|---|---|---|---|
| `.gitmodules` | 3 | `external/orion-gtk` points to `kagisearch/orion-linux` | Repoint to `DoublOne-Studios/orion-linux` once that fork exists |
| (repository) | | `.gitmodules` lists two submodules, but no submodule commits are recorded | Add gitlinks for `external/orion-gtk` and `external/vcpkg` |
| `vendor/CEF_VERSION` | | CEF pin is not committed (`/vendor` is gitignored) | Commit a pin, for example `official:158.0.6+g23f1736+chromium-158.0.8127.89` |
| `ports/webkit-win/WEBKIT_REF` | 1 | Commit in Kagi's private `kagisearch/webkit` fork | Needs a public WebKit fork and a reachable commit |
| `ports/webkit-win/vcpkg.json` | 5 | Homepage `github.com/kagisearch/webkit` | Update with the WebKit fork |
| `scripts/fetch_webkit_src.py.cmd` | 17 | WebKit source tarballs from `gs://kagi-orion-windows-artifacts/webkit-src`, no fallback | New source location, or build from a git fork |
| `Directory.Build.props` | 56, 97 | vcpkg binary cache on the Kagi bucket; WebKit source fetch target | New cache location (a Blink-only build already avoids both) |
| `vcpkg.cmd` | 10 | Default `VCPKG_BINARY_SOURCES` on the Kagi bucket | New cache location |
| `cef.py.cmd` | 74, 78, 79 | `cef`, `cef_profdata` and `cef_wpr` paths in the Kagi bucket | Remove or repoint (official CEF builds do not need them) |
| `cef.py.cmd` | 48 to 53, 258, 588, 896, 1076, 1824, 1846, 1992, 2079 | Requires an `@kagi.com` gcloud account for source builds, PGO and recording | Remove the account gate |
| `cef.py.cmd` | 501 | Download cache in `%LocalAppData%\Kagi\Orion\cef_cache` | Rename the folder |
| `cef.py.cmd` | 9, 141, 172 | Help text says `switch official latest`; the channel is `stable` | Fix the help text |
| `scripts/ensure_kagi_gcs_auth.py.cmd`, `scripts/check_kagi_gcs_auth.cmd`, `scripts/gcloudtest.bat` | whole files | `@kagi.com` gcloud account checks and a bucket listing test | Remove |
| `install_dev_tools.bat` | 28 to 46 | Installs gcloud and tells users to check the Kagi bucket | Drop gcloud and the bucket step |

## CI

| File | Line | What it is | Action needed |
|---|---|---|---|
| `.github/actions/setup/action.yml` | 16 | `owner: kagisearch` | Rewrite for this repository |
| `.github/actions/setup/action.yml` | 35, 36 | Kagi GCP service account and workload identity provider | Remove or replace |
| `.github/workflows/build.yaml` | 32, 33, 90, 91 | `KAGI_CI_READ_APP_ID` and `KAGI_CI_READ_PRIVATE_KEY` | Replace with this repository's secrets |
| `.github/workflows/build.yaml` | 23, 82 | Kagi runners `windows-larger-runner`, `windows-giant-runner` | Use available runners |
| `.github/workflows/generate-builder-image.yaml` | 24 | Kagi runner `windows-image-generation-runner` | Use available runners or remove |

## App identity, signing and data paths

| File | Line | What it is | Action needed |
|---|---|---|---|
| `OrionPackage/Package.appxmanifest` | 10 to 19, 37 | Package identity GUID, `CN=KagiWin`, publisher `aki`, display name `OrionPackage` | Replace with Partner Center identity |
| `OrionPackage/OrionPackage.wapproj` | 33, 48 | Kagi test certificate thumbprint | Remove; Store submissions are signed by the Store |
| `OrionPackage/OrionPackage_TemporaryKey.pfx` | | Committed test signing key | Remove from the repository |
| `OrionBackend/common_db.cpp`, `OrionBackend/exports.cpp`, `OrionBackend/utils.cpp`, `OrionBackend/cef.cpp` | 14, 272, 73 and 114, 1355 | App id `com.kagi.orion`, also the data folder `%LocalAppData%\com.kagi.orion` | Change only with a data migration, or keep |
| `Orion/Services/SingleInstance.cs` | 24, 27 | Mutex and pipe names `Orion.com.kagi.orion.Profile.*` | Change together with the app id |

## Links and Kagi services in the app

| File | Line | What it is | Action needed |
|---|---|---|---|
| `Orion/Controls/StartPage.xaml` | 32, 56 | Links to `orionfeedback.org` and `help.kagi.com/orion` | Point to this repository's Issues and docs |
| `Orion/Views/SettingsPage.xaml` | 1870 | "Learn more about Orion+" (`browser.kagi.com`) | Remove or keep, depending on the Kagi agreement |
| `Orion/Views/SettingsPage.xaml` | 1893, 1896 | About page says "A WebKit-based browser"; "Visit Website" opens `orionbrowser.com` | Update the text and the link |
| `Orion/Views/SettingsPage.xaml` | 1462, 1505 | "Show Kagi Privacy Pass on Toolbar", "Ask Kagi" | Product decision |
| `Orion/Views/MainWindowContent.Menu.cs` | 509 | "Translate with Kagi" (disabled menu item) | Product decision |
| `Orion/Models/SearchEngines.cs`, `Orion/ViewModels/MainWindowViewModel.cs`, `Orion/Views/SettingsPage.General.cs`, `Orion/Views/SettingsPage.Search.cs` | 19 to 25; 835, 1405; 33 to 35, 191; 30 to 32, 78, 79 | Kagi as the default search engine and `https://kagi.com/` as the default homepage | Product decision; `UnitTest/NormalizeUrlTests.cs` and `UnitTest/WebContextMenuTests.cs` assert the defaults |
| orion-linux `core/settings.h` | 20 | Default homepage `https://kagi.com/` | Change in the orion-linux fork, if wanted |
| orion-linux `core/webextensions/extension_list.json` | 227 | Extension served from `cdn.kagi.com` | Change in the orion-linux fork |

## Kept on purpose

| File | Line | What it is |
|---|---|---|
| `LICENSE` | 190 | `Copyright 2026 Kagi Inc.` |
| `OrionBackend/webkit/WebKitBrowserWindow.cpp` | 55, 461, 1040 | Comments describing APIs added in Kagi's WebKit fork |
| `docs/web_extension_history_research.md` | 128 | Link to a historical `kagisearch` pull request |
| `docs_ai/profile_storage.md`, `docs_ai/web_extensions_porting.md`, `docs_ai/extension_testing_research.md`, `docs_ai/webdriver_bidi_design.md` | various | Accurate descriptions of the current code and its history |

## Not found

- No `NOTICE` file.
- No issue templates in `.github/`.
- No crash-report upload endpoint. The crash-report setting exists in Settings but nothing uploads.
- No Kagi sync server URL. The sync OAuth authority in orion-linux is a placeholder.
- No personal Kagi email addresses. The only `@kagi.com` references are the gcloud account filters listed above.
