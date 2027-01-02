# Ad and tracker blocking

"Block ads and trackers" (Settings > Privacy) stops requests to known ads and
trackers on the Blink engine. On by default. Brave's
[adblock-rust](https://github.com/brave/adblock-rust) does the matching; the
rules are EasyList (ads) and EasyPrivacy (trackers).

## Pieces

| Where | What |
|---|---|
| `OrionAdblock/` | Rust crate that wraps adblock-rust in four C functions; builds `orion_adblock.dll` |
| `OrionBackend/ad_blocker.cpp` | Loads that DLL from `engines\blink\`, reads the lists on a background thread, answers "block this?" |
| `PageRequestHandler` in `OrionBackend/cef.cpp` | Asks for every request a page makes (CEF's IO thread) and cancels the ones to block |
| `Orion/Services/AdBlocker.cs` | Follows the setting, refreshes the lists, tells the engine, reports its state to Settings |
| `Orion/Utilities/FilterLists.cs` | Downloads the lists and decides when they are old (unit tests: `UnitTest/FilterListsTests.cs`) |

The setting is `settings::privacy::block_ads_and_trackers`, Orion's own key.
The core has filter-list tables and an update service, written for the GTK
app; Windows doesn't use them yet.

## Lists

Orion downloads the lists from easylist.to into
`%LOCALAPPDATA%\com.kagi.orion\data\filter-lists\`, only while the setting is
on, and again once they are four days old. A new install blocks nothing until
the first download is done, a moment after the first start. They aren't shipped with Orion or
kept in this repository: they have their own licences (GPL-3.0 / CC BY-SA 3.0).
All profiles share the folder. Any `.txt` file in it is used.

## Rules of the request check

- Never the page itself (`RT_MAIN_FRAME`), so every address still opens.
- Only http(s) requests from http(s) pages: Chromium's pages and extensions
  are left alone.
- The asking frame's origin decides what counts as third party. A sandboxed
  frame has none, so the page's address is used.
- Redirects are checked again with their new address.
- Any failure (no DLL, no lists, a request that can't be parsed) lets the
  request through.

## Not covered yet

- Hiding the empty boxes ads leave behind, and YouTube's ads (they need the
  lists' cosmetic and script rules).
- Requests from service workers, and WebSockets.
- Exceptions per site.
- WebKit.

## Building

`OrionAdblock.vcxproj` runs cargo. Rust is optional: if `cargo.exe` isn't in
`%CARGO_HOME%\bin` or `%USERPROFILE%\.cargo\bin`, the build prints a warning
and leaves the DLL out, and Settings says so. `check_publish_layout.py.cmd`
requires it in releases. When you change a function's signature in
`src/lib.rs`, raise `ABI_VERSION` there and `kAbiVersion` in `ad_blocker.cpp`.

```batch
cd OrionAdblock
cargo test
cargo run --release --example measure -- easylist.txt easyprivacy.txt
```

`measure` prints how long real lists take to load and to check a request. In
January 2027: 0.09 s for both lists, 3 µs per request (Linux, cloud machine).
