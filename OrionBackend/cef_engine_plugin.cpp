#include "pch.h"

#include "forwarding_engine.h"
#include "host_shim.h"

namespace {

class CefEngine final : public ForwardingEngine {
public:
    EngineId engineId() const override { return EngineId::Blink; }
    std::string getChromeExtensions() override { return ::getChromeExtensions(); }
    void setChromeExtensionsChangedCallback(ChromeExtensionsChangedCallback cb) override
    {
        ::setChromeExtensionsChangedCallback(cb);
    }
    void showExtensionPopup(HWND mainWindowHwnd, const char* url, int32_t right, int32_t bottom) override
    {
        ::showExtensionPopup(mainWindowHwnd, url, right, bottom);
    }
    // Blink runs Chromium's own extensions, not the core module's; the host
    // treats a null bridge as "extensions unsupported" (NullScriptBridge).
    orion::ScriptBridge* createScriptBridge() override { return nullptr; }
};

CefEngine g_engine;

} // namespace

extern "C" __declspec(dllexport) BrowserEngine* __cdecl OrionCreateEngine(const HostServices* host)
{
    return orionHostShimInit(host) ? &g_engine : nullptr;
}
