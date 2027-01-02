#pragma once

#include <string>

// Blocks requests to ads and trackers with adblock-rust
// (engines\blink\orion_adblock.dll, built from OrionAdblock\). Blink only.
// The DLL is optional: without it nothing is blocked.

// The filter lists (*.txt) in `folder` decide from now on; null or empty turns
// the blocker off. Reads the lists in the background, so the first requests
// after turning it on can still get through. Returns false if the DLL is
// missing. UI thread.
bool setAdBlockLists(const wchar_t* folder);

// Waits for a list load that is still running, and turns the blocker off.
void stopAdBlocker();

// Any thread.
bool adBlockerIsOn();

// Whether the lists block this request. `source` is the page or origin asking
// for it, `type` a name adblock-rust knows ("script", "image", ...). Any
// thread.
bool adBlockerBlocks(const std::string& url, const std::string& source,
                     const char* type, const std::string& method);
