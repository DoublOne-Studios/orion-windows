#include "pch.h"
#include "ad_blocker.h"
#include "engine_impl.h"
#include "host_api.h"
#include "url_trackers.h"
#include "utils.h"
#include "common/src/log.h"
#include <src/file_system.h>

#include "include/cef_app.h"
#include "include/cef_browser.h"
#include "include/cef_client.h"
#include "include/cef_command_handler.h"
#include "include/cef_command_line.h"
#include "include/cef_cookie.h"
#include "include/cef_task.h"
#include "include/cef_parser.h"
#include "include/cef_values.h"
#include "include/cef_version_info.h"
#include "include/cef_request_context.h"
#include "include/cef_devtools_message_observer.h"
#include "include/cef_id_mappers.h"
#include "include/base/cef_logging.h"
#include "include/base/cef_callback.h"
#include "include/wrapper/cef_closure_task.h"
#include "include/cef_download_handler.h"
#include "include/cef_context_menu_handler.h"
#include "include/cef_find_handler.h"
#include "include/cef_permission_handler.h"
#include "include/cef_jsdialog_handler.h"

#include "download_bridge.h"
#include "window/orion_webview_tabview_widgets/scripts/autofill_scripts.h"

#include <algorithm>
#include <atomic>
#include <cmath>
#include <commctrl.h>
#include <dwmapi.h>
#include <filesystem>
#include <memory>
#include <set>
#include <shlobj.h>

// ---------------------------------------------------------------------------
// CEF browser engine — windowed implementation with external message pump.
//
// CEF's browser UI thread is the WinUI thread. We drive CEF's message loop
// via CefDoMessageLoopWork() called from C# whenever a Win32 auto-reset
// event is signalled by OnScheduleMessagePumpWork(). This mirrors the
// proven pattern used for TickOrionCore() and avoids relying on WinUI's
// ASTA message loop to dispatch messages to a custom window.
// ---------------------------------------------------------------------------

// Auto-reset event signalled by OnScheduleMessagePumpWork().
// C# waits on this and calls PumpCefMessageLoop() on the UI thread.
static HANDLE g_cef_wakeup_event = nullptr;

// ---------------------------------------------------------------------------
// Chrome extensions (experimental). CEF runs Chrome extensions only in
// Chrome-style browsers; Alloy style has no extension system, so Chromium's
// own (chrome://extensions, Web Store installs, content scripts) comes with
// Chrome style. Two switches, read from the process environment:
//  - ORION_CEF_CHROME_STYLE     any value creates tab and popup browsers in
//                               Chrome style (toolbar-less children of the tab
//                               host). The app sets or clears it before loading
//                               this plugin, from the profile's Chrome
//                               extensions setting (ChromeExtensions.cs); a
//                               developer can force it with "1". Latched at the
//                               first browser, so a change applies on relaunch.
//  - ORION_CEF_LOAD_EXTENSION   ';'-separated unpacked extension folders,
//                               passed to Chromium's --load-extension. A
//                               developer switch; nothing in the app sets it.
// ---------------------------------------------------------------------------

static std::wstring readEnvVar(const wchar_t* name)
{
    DWORD size = GetEnvironmentVariableW(name, nullptr, 0);
    if (size == 0)
        return {};
    std::wstring value(size, L'\0');
    DWORD written = GetEnvironmentVariableW(name, value.data(), size);
    value.resize(written);
    return value;
}

static cef_runtime_style_t browserRuntimeStyle()
{
    static const cef_runtime_style_t style =
        readEnvVar(L"ORION_CEF_CHROME_STYLE").empty() ? CEF_RUNTIME_STYLE_ALLOY
                                                      : CEF_RUNTIME_STYLE_CHROME;
    return style;
}

// Destroys a tab's browser window. With Chrome style CEF answers that by
// posting WM_CLOSE to the top-level window around it
// (ChromeBrowserHostImpl::WindowDestroyed), which would close Orion's own
// window along with the tab. Take the browser window out of it first.
static void destroyBrowserWindow(HWND hwnd)
{
    if (browserRuntimeStyle() == CEF_RUNTIME_STYLE_CHROME) {
        ShowWindow(hwnd, SW_HIDE);
        SetParent(hwnd, nullptr);
    }
    DestroyWindow(hwnd);
}

// Client for browsers Chromium creates by itself (see EngineWindowClient).
static CefRefPtr<CefClient> createEngineWindowClient();

// ---------------------------------------------------------------------------
// CefApp — external message pump integration.
// ---------------------------------------------------------------------------

class OrionCefApp : public CefApp,
                    public CefBrowserProcessHandler
{
public:
    CefRefPtr<CefBrowserProcessHandler> GetBrowserProcessHandler() override
    {
        return this;
    }

    // Chrome style only: an extension opening a page, or a Web Store install
    // confirming itself, makes Chromium open a browser window of its own.
    CefRefPtr<CefClient> GetDefaultClient() override
    {
        return browserRuntimeStyle() == CEF_RUNTIME_STYLE_CHROME ? createEngineWindowClient() : nullptr;
    }

    void OnBeforeCommandLineProcessing(
        const CefString& process_type,
        CefRefPtr<CefCommandLine> command_line) override
    {
        // Blink features whose flow needs browser UI or backends this
        // integration doesn't provide. Sites feature-detect them and fall
        // back to paths Orion serves; exposed-but-unservable means dead-end
        // buttons and prompts that alloy style silently ignores.
        //  - UserMediaElement(+Legacy): PEPC <usermedia> element — consent
        //    must flow through getUserMedia and the app's consent seam, not
        //    Chrome's prompt path (OnShowPermissionPrompt).
        //  - FedCm: account-chooser UI; absent, sign-in libraries fall back
        //    to their popup flow.
        //  - WebUSB/Serial/WebHID/WebBluetooth: need device-chooser UI (CEF
        //    has only file choosers). Absent under the WebKit engine too.
        //  - Notifications/PushMessaging: no display path or push backend;
        //    the permission can never be granted, so sites nag for nothing.
        // WebAuthn and WebShare stay enabled: Windows serves both through OS
        // surfaces (Windows Security dialog / share sheet), no Chrome UI.
        //
        // Also disabled, on principle rather than for UI reasons: the Privacy
        // Sandbox advertising stack (Topics, Attribution Reporting, Protected
        // Audience/FLEDGE, Shared Storage, Private State Tokens, Fenced
        // Frames) — vendor-unilateral tracking/advertising APIs with formal
        // negative positions from Mozilla and Apple; Orion refuses them
        // regardless of engine.
        command_line->AppendSwitchWithValue(
            "disable-blink-features",
            "UserMediaElement,UserMediaElementLegacy,FedCm,WebUSB,Serial,"
            "WebHID,WebBluetooth,Notifications,PushMessaging,"
            "TopicsAPI,TopicsDocumentAPI,TopicsImgAPI,AttributionReporting,"
            "Fledge,AdInterestGroupAPI,SharedStorageAPI,"
            "InterestGroupsInSharedStorageWorklet,PrivateStateTokens,"
            "FencedFrames");

        // PaymentRequest (needs the payment-sheet UI) ignores blink feature
        // flags: ApplyWebPreferences re-drives it per WebView from the
        // kWebPayments base feature, so disable that instead.
        std::string disabledFeatures =
            command_line->GetSwitchValue("disable-features").ToString();
        std::string extraDisabled = "WebPayments";

        // Experimental: unpacked Chrome extensions (see browserRuntimeStyle).
        // Chromium ignores --load-extension unless this feature is off.
        std::wstring extensionDirs = readEnvVar(L"ORION_CEF_LOAD_EXTENSION");
        if (!extensionDirs.empty()) {
            for (wchar_t& c : extensionDirs) {
                if (c == L';')
                    c = L',';
            }
            command_line->AppendSwitchWithValue("load-extension", extensionDirs);
            extraDisabled += ",DisableLoadExtensionCommandLineSwitch";
        }

        command_line->AppendSwitchWithValue("disable-features",
            disabledFeatures.empty() ? extraDisabled
                                     : disabledFeatures + "," + extraDisabled);

        // Extensions live in the profile, not in the browser style: without
        // this, the ones installed earlier would keep running their
        // background pages after the user turned the setting off.
        if (process_type.empty() && browserRuntimeStyle() != CEF_RUNTIME_STYLE_CHROME)
            command_line->AppendSwitch("disable-extensions");

        // Origin trials let token-holding sites enable experimental Blink
        // features per page, validated against a Google key baked into
        // libcef — features that can assume Chrome UI Orion doesn't have
        // (PEPC above reached us this way). Replacing the key with one that
        // signed nothing disables all trials, deprecation trials included,
        // like Android WebView's experimental-trial ban. The parser only
        // accepts well-formed 32-byte base64; on parse failure Google's
        // default key stays active.
        command_line->AppendSwitchWithValue("origin-trial-public-key",
                                            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=");

        // Route HTTP auth challenges (401/407) to GetAuthCredentials instead
        // of Chrome's LoginHandler: CreateLoginDelegate prefers Chrome's
        // tab-modal login UI whenever the request has a WebContents, and that
        // UI cannot render in our embedding — challenges died with
        // ERR_INVALID_AUTH_CREDENTIALS before ever reaching the client API.
        command_line->AppendSwitch("disable-chrome-login-prompt");

        // Print preview is Chrome tab-modal UI that alloy-style browsers
        // can't show, so Print() and window.print() did nothing. Without it
        // Chromium falls back to the Windows print dialog.
        command_line->AppendSwitch("disable-print-preview");

        // Disable CEF's own DirectComposition — it conflicts with WinUI's
        // DirectComposition layer when the browser HWND has WS_EX_LAYERED.
        //command_line->AppendSwitch("disable-direct-composition");

        // Run the GPU service in the browser process to reduce IPC overhead.
        //command_line->AppendSwitch("in-process-gpu");

        // Enable Chromium logging to stderr (shows in VS Output/debugger).
        //command_line->AppendSwitchWithValue("enable-logging", "stderr");
        //command_line->AppendSwitchWithValue("v", "1");

        // Ensure sandbox is disabled for all process types (settings.no_sandbox
        // only affects the browser process; child processes need the switch).
        //command_line->AppendSwitch("no-sandbox");
    }

    // Called by CEF (from any thread) when work is available.
    // We signal the wakeup event so the C# watcher thread enqueues a pump
    // on the UI thread via DispatcherQueue.
    void OnScheduleMessagePumpWork(int64_t /*delay_ms*/) override
    {
        if (g_cef_wakeup_event)
            SetEvent(g_cef_wakeup_event);
    }

    IMPLEMENT_REFCOUNTING(OrionCefApp);
};

static CefRefPtr<OrionCefApp> g_cef_app;

// ---------------------------------------------------------------------------
// CEF logging — route CEF wrapper log messages through orion::log_*.
// ScopedEarlySupport handles pre-CefInitialize logging from libcef_dll_wrapper.
// Post-init logging is controlled by CefSettings.log_severity/log_file.
// ---------------------------------------------------------------------------

static bool cefLogHandler(const char* log_line)
{
    // Route to orion::log_info — the log_line already includes severity prefix.
    orion::log_info("CEF: %s", log_line);
    return true; // suppress default stderr/OutputDebugString
}

static cef::logging::ScopedEarlySupport::Config g_cef_log_config = {
    .min_log_level = cef::logging::LOG_INFO,
    .vlog_level = 0,
    .log_prefix = "CEF",
    .log_process_id = false,
    .log_thread_id = true,
    .log_timestamp = false,
    .log_tickcount = false,
    .formatted_log_handler = cefLogHandler,
};
static cef::logging::ScopedEarlySupport g_cef_early_logging(g_cef_log_config);

// Undoes the COM setup .NET did on this thread before Main. Chromium's child
// processes choose the threading model themselves: the one that hands a
// finished download to Windows' security check needs the opposite of .NET's,
// and crashed on it.
static void leaveComApartment()
{
    for (int i = 0; i < 8; ++i) {
        APTTYPE type;
        APTTYPEQUALIFIER qualifier;
        // Not initialized; "implicit" means that only other threads are.
        if (FAILED(CoGetApartmentType(&type, &qualifier))
            || qualifier == APTTYPEQUALIFIER_IMPLICIT_MTA)
            return;
        CoUninitialize();
    }
}

int checkBrowserSubprocess()
{
    leaveComApartment();
    CefMainArgs main_args(GetModuleHandle(nullptr));
    if (!g_cef_app) g_cef_app = new OrionCefApp();
    int exit_code = CefExecuteProcess(main_args, g_cef_app, nullptr);
    return exit_code;
}

static bool g_cef_initialized = false;
static bool g_shutting_down = false;
// Browsers created (OnAfterCreated) and not yet destroyed (OnBeforeClose).
// cleanBrowserEngine() pumps until this drains to zero before CefShutdown().
static int  g_live_browser_count = 0;
// Profile this process's CEF instance is bound to (set at CefInitialize;
// one profile per process).
static int64_t g_cef_profile_id = 0;
// Shared in-memory request context for private/incognito views. Created
// lazily on the first private view. It lives while any private window is
// open (the host reports that through setPrivateSessionOpen; a private window
// showing only the start page has no view, but its session must survive) or
// any private view, including a popup, remains. Then it is released,
// discarding cookies, storage and cache.
static CefRefPtr<CefRequestContext> g_private_context;
static int g_private_view_count = 0;
static bool g_private_windows_open = false;

static void releasePrivateContextIfDone()
{
    if (!g_private_windows_open && g_private_view_count == 0 && g_private_context) {
        g_private_context = nullptr;
        orion::log_info("CEF: Released private CefRequestContext (private session ended)");
    }
}

// ---------------------------------------------------------------------------
// Autofill script injection.
// ---------------------------------------------------------------------------

// Polyfill so the GTK autofill scripts (which call
// window.webkit.messageHandlers.X.postMessage()) work in CEF.
// Routes messages through console.log with a parseable prefix.
static const char* s_messageHandlersShim = R"js(
if (!window.webkit) {
    window.webkit = { messageHandlers: {} };
    window.webkit.messageHandlers['inputFocus'] = {
        postMessage: function(data) {
            console.log('__ORION_MSG__:inputFocus:' + JSON.stringify(data));
        }
    };
    window.webkit.messageHandlers['formSubmit'] = {
        postMessage: function() {
            console.log('__ORION_MSG__:formSubmit');
        }
    };
}
)js";

static void injectAutofillScripts(CefRefPtr<CefFrame> frame)
{
    std::string url = frame->GetURL();
    // Not into extension pages (a password manager's own login form must not
    // offer its master password to Orion) or Chromium's internal ones.
    if (url.starts_with("chrome-extension://") || url.starts_with("chrome://"))
        return;
    frame->ExecuteJavaScript(s_messageHandlersShim, url, 0);
    frame->ExecuteJavaScript(orion::gtk::get_autofill_script(), url, 0);
    frame->ExecuteJavaScript(orion::gtk::get_input_focus_script(), url, 0);
    frame->ExecuteJavaScript(orion::gtk::get_form_submit_script(), url, 0);
}

// ---------------------------------------------------------------------------
// Per-browser state.
// ---------------------------------------------------------------------------

struct BrowserEntry
{
    CefRefPtr<CefBrowser> browser;
    CefRefPtr<CefBrowser> devToolsBrowser;  // the frontend inspecting `browser`, while open
    BrowserCallbacks callbacks;
    HWND mainWindowHwnd = nullptr;
    HWND popupParentHwnd = nullptr;
    bool errorPagePending = false;
    std::string customUserAgent;
    CefRefPtr<CefRegistration> devToolsRegistration;
    int nextDevToolsMsgId = 1;
    int pendingSnapshotMsgId = 0;  // 0 = no snapshot in flight
    int64_t profileId = 0;
    bool isElementFullscreen = false;
    bool isPrivate = false;
    bool closeInitiated = false;   // close came from our code, not the page
};

// Popups CEF has accepted (OnBeforePopup) but not yet registered in
// g_browsers (OnAfterCreated). forgetMainWindow sweeps these too: an opener
// can close in between.
static std::vector<std::weak_ptr<BrowserEntry>> g_pending_popup_entries;

// Addresses visited in private views stay out of the log.
static const wchar_t* logUrl(const BrowserEntry& entry, const std::wstring& url)
{
    return entry.isPrivate ? L"(private)" : url.c_str();
}

static const char* logUrl(const BrowserEntry& entry, const std::string& url)
{
    return entry.isPrivate ? "(private)" : url.c_str();
}

// ---------------------------------------------------------------------------
// Tab snapshot capture — requests a screenshot of the current viewport via
// the DevTools protocol (Page.captureScreenshot); the JPEG bytes are
// delivered through the view's snapshotTaken callback.
// ---------------------------------------------------------------------------

static void requestSnapshot(BrowserEntry& entry, int32_t /*maxPixelWidth*/)
{
    // maxPixelWidth is currently ignored: downscaling via the CDP clip.scale
    // parameter correlated with renderer crashes (blink DCHECK), so CEF
    // captures at native viewport size for now and the consumer scales.
    if (!entry.browser) return;
    auto params = CefDictionaryValue::Create();
    // Thumbnail-quality JPEG: results of any size arrive intact (verified
    // to 6.8MB), but base64 JSON round-trips make large captures needlessly
    // expensive to transport and parse.
    params->SetString("format", "jpeg");
    params->SetInt("quality", 60);
    // Pass 0 and use the returned id: explicit ids that collide with one
    // already used (e.g. by applyColorSchemeOverride's auto-assigned call)
    // are silently replaced by CEF, so the passed-in value can't be trusted.
    int msgId = entry.browser->GetHost()->ExecuteDevToolsMethod(
        0, "Page.captureScreenshot", params);
    if (msgId != 0)
        entry.pendingSnapshotMsgId = msgId;
    else if (entry.callbacks.snapshotTaken)
        entry.callbacks.snapshotTaken(nullptr, 0);
}

// DevTools observer that receives method results for this browser: snapshot
// results are routed by message id; everything else is treated as a
// Runtime.evaluate result for credential scraping (passwords flow through
// CEF's internal DevTools pipe instead of console.log).
class OrionDevToolsObserver : public CefDevToolsMessageObserver
{
public:
    explicit OrionDevToolsObserver(std::shared_ptr<BrowserEntry> entry)
        : m_entry(std::move(entry))
    {}

    void OnDevToolsMethodResult(CefRefPtr<CefBrowser> /*browser*/,
                                int message_id,
                                bool success,
                                const void* result,
                                size_t result_size) override
    {
        if (m_entry->pendingSnapshotMsgId != 0 &&
            message_id == m_entry->pendingSnapshotMsgId) {
            m_entry->pendingSnapshotMsgId = 0;
            handleSnapshotResult(success, result, result_size);
            return;
        }

        if (!result || result_size == 0) return;
        if (!success) {
            orion::log_warning("CEF: DevTools call %d failed: %.*s", message_id,
                static_cast<int>((std::min)(result_size, size_t(300))), static_cast<const char*>(result));
            return;
        }
        if (!m_entry->callbacks.formSubmit) return;

        auto parsed = CefParseJSON(result, result_size, JSON_PARSER_RFC);
        if (!parsed) return;

        auto dict = parsed->GetDictionary();
        if (!dict || !dict->HasKey("result")) return;

        auto resultDict = dict->GetDictionary("result");
        if (!resultDict || resultDict->GetString("type") != "object") return;

        // Runtime.evaluate wraps the object in a "result" with preview/properties.
        // For simple objects, the value is serialized via "value" when
        // returnByValue is true.
        if (!resultDict->HasKey("value")) return;
        auto valueDict = resultDict->GetDictionary("value");
        if (!valueDict) return;

        std::string username, password;
        if (valueDict->HasKey("username") &&
            valueDict->GetType("username") == VTYPE_STRING)
            username = valueDict->GetString("username");
        if (valueDict->HasKey("password") &&
            valueDict->GetType("password") == VTYPE_STRING)
            password = valueDict->GetString("password");

        if (username.empty() || password.empty()) return;

        auto outDict = CefDictionaryValue::Create();
        outDict->SetString("username", username);
        outDict->SetString("password", password);
        auto outVal = CefValue::Create();
        outVal->SetDictionary(outDict);
        std::string json = CefWriteJSON(outVal, JSON_WRITER_DEFAULT);
        m_entry->callbacks.formSubmit(json.c_str());
    }

private:
    void handleSnapshotResult(bool success, const void* result, size_t result_size)
    {
        if (!m_entry->callbacks.snapshotTaken)
            return;

        if (!success || !result || result_size == 0) {
            m_entry->callbacks.snapshotTaken(nullptr, 0);
            return;
        }

        auto parsed = CefParseJSON(result, result_size, JSON_PARSER_RFC);
        auto dict = parsed ? parsed->GetDictionary() : nullptr;
        if (!dict || !dict->HasKey("data")) {
            m_entry->callbacks.snapshotTaken(nullptr, 0);
            return;
        }

        auto decoded = CefBase64Decode(dict->GetString("data"));
        size_t decodedSize = decoded ? decoded->GetSize() : 0;
        if (!decodedSize) {
            m_entry->callbacks.snapshotTaken(nullptr, 0);
            return;
        }

        std::vector<unsigned char> img(decodedSize);
        decoded->GetData(img.data(), decodedSize, 0);
        m_entry->callbacks.snapshotTaken(img.data(), static_cast<int32_t>(decodedSize));
    }

    std::shared_ptr<BrowserEntry> m_entry;
    IMPLEMENT_REFCOUNTING(OrionDevToolsObserver);
};

static std::unordered_map<HWND, std::shared_ptr<BrowserEntry>> g_browsers;

// Engine preferences, stored here because CEF may not be initialized yet
// when a setting arrives; applied as profile preferences once it is
// (see applyEnginePreferences).
static int g_minimum_font_size = 0;  // px; 0 = no minimum
static bool g_javascript_enabled = true;
// Chromium's built-in popup blocker: -1 = untouched (Chromium default,
// blocks gesture-less popups before OnBeforePopup fires), 0 = disabled
// (the app's popup setting owns the policy), 1 = enabled.
static int g_native_popup_blocking = -1;
static void applyEnginePreferences();
static void deleteOldCookies();
static void deleteCookiesOnQuit();

// Set by setPrivacyOptions. The tracker mode has an atomic copy because
// requests read it on CEF's IO thread.
static PrivacyOptions g_privacy;
static std::atomic<int32_t> g_remove_trackers_mode{PrivacyOptions::RemoveTrackersNever};

// Process-default user agent (CefSettings.user_agent: User-Agent header and
// navigator.userAgent for every view). Resolved from the profile's setting
// by C# after LoadBrowserEngine; latched here because CEF initializes lazily
// at the first createBrowserView.
static std::wstring g_default_user_agent;

// ---------------------------------------------------------------------------
// Media-access permission requests (getUserMedia / getDisplayMedia).
// Each request is parked here until C# resolves it via
// RespondToMediaAccessPermissionRequest; dropping an entry's callback ref
// makes CEF cancel (deny) the request, which is how view close and engine
// shutdown clean up pending requests.
// ---------------------------------------------------------------------------

struct PendingMediaAccessRequest
{
    CefRefPtr<CefMediaAccessCallback> callback;
    uint32_t requestedPermissions = 0;
    int browserId = 0;
};

static std::unordered_map<int64_t, PendingMediaAccessRequest> g_pendingMediaRequests;
static int64_t g_nextMediaRequestId = 1;

// ---------------------------------------------------------------------------
// HTTP-auth challenges (401 from a server / 407 from a proxy), parked the
// same way as media requests until C# resolves them via
// RespondToAuthCredentials. Entries are cancelled explicitly when their view
// closes or the engine shuts down.
// ---------------------------------------------------------------------------

struct PendingAuthRequest
{
    CefRefPtr<CefAuthCallback> callback;
    int browserId = 0;
};

static std::unordered_map<int64_t, PendingAuthRequest> g_pendingAuthRequests;
static int64_t g_nextAuthRequestId = 1;

static int32_t toWebMediaPermissions(uint32_t cefPermissions)
{
    int32_t result = WebMediaPermissionNone;
    if (cefPermissions & CEF_MEDIA_PERMISSION_DEVICE_VIDEO_CAPTURE)
        result |= WebMediaPermissionCamera;
    if (cefPermissions & CEF_MEDIA_PERMISSION_DEVICE_AUDIO_CAPTURE)
        result |= WebMediaPermissionMicrophone;
    if (cefPermissions & (CEF_MEDIA_PERMISSION_DESKTOP_VIDEO_CAPTURE |
                          CEF_MEDIA_PERMISSION_DESKTOP_AUDIO_CAPTURE))
        result |= WebMediaPermissionScreenShare;
    return result;
}

// Effective UI appearance for prefers-color-scheme. Forced per browser via
// DevTools emulation: alloy-style browsers' web prefs otherwise follow the OS
// NativeTheme, which official CEF builds cannot re-drive at runtime. Applied
// in OnAfterCreated and swept over live browsers on change.
static bool g_useDarkAppearance = false;

static void applyColorSchemeOverride(CefRefPtr<CefBrowser> browser)
{
    auto feature = CefDictionaryValue::Create();
    feature->SetString("name", "prefers-color-scheme");
    feature->SetString("value", g_useDarkAppearance ? "dark" : "light");
    auto features = CefListValue::Create();
    features->SetSize(1);
    features->SetDictionary(0, feature);
    auto params = CefDictionaryValue::Create();
    params->SetList("features", features);
    browser->GetHost()->ExecuteDevToolsMethod(0, "Emulation.setEmulatedMedia", params);
}

// Per-view UA override (DevTools emulation): drives navigator.userAgent and,
// because no userAgentMetadata is provided, disables Sec-CH-UA client hints
// for the view's navigations. An empty string clears back to the process
// default. Takes effect from the next navigation.
static void applyUserAgentOverride(BrowserEntry& entry)
{
    if (!entry.browser) return;
    auto params = CefDictionaryValue::Create();
    params->SetString("userAgent", entry.customUserAgent);
    entry.browser->GetHost()->ExecuteDevToolsMethod(0, "Emulation.setUserAgentOverride", params);
}



// The request's type in the words of adblock-rust's Request::new.
static const char* adBlockType(cef_resource_type_t type)
{
    switch (type) {
    case RT_SUB_FRAME:     return "sub_frame";
    case RT_STYLESHEET:    return "stylesheet";
    case RT_SCRIPT:        return "script";
    case RT_IMAGE:         return "image";
    case RT_FONT_RESOURCE: return "font";
    case RT_OBJECT:        return "object";
    case RT_MEDIA:         return "media";
    case RT_XHR:           return "xhr";
    case RT_PING:          return "ping";
    default:               return "other";
    }
}

static bool isWebUrl(std::string_view url)
{
    return url.starts_with("https://") || url.starts_with("http://");
}

// ---------------------------------------------------------------------------
// Per-request pass: stops requests the ad blocker's lists name, removes
// tracking parameters from page addresses when the privacy setting asks for
// it, overrides the User-Agent header when a custom UA is set, and strips
// Sec-CH-UA* client-hint headers unless the view keeps Chromium's own UA —
// their brand metadata comes from Chromium's version, not the configured UA,
// so they would contradict it.
// ---------------------------------------------------------------------------

class PageRequestHandler : public CefResourceRequestHandler
{
public:
    // `initiator` is the origin that asks for the request.
    PageRequestHandler(const std::string& ua, bool removeTrackers, bool keepClientHints,
                       const std::string& initiator)
        : m_ua(ua), m_removeTrackers(removeTrackers), m_keepClientHints(keepClientHints)
        , m_initiator(initiator) {}

    cef_return_value_t OnBeforeResourceLoad(
        CefRefPtr<CefBrowser>, CefRefPtr<CefFrame>,
        CefRefPtr<CefRequest> request, CefRefPtr<CefCallback>) override
    {
        // Also called for each redirect, with its new address.
        if (isAdOrTracker(request))
            return RV_CANCEL;

        if (!m_keepClientHints) {
            CefRequest::HeaderMap headers;
            request->GetHeaderMap(headers);
            for (auto it = headers.begin(); it != headers.end();) {
                if (_wcsnicmp(it->first.ToWString().c_str(), L"sec-ch-ua", 9) == 0)
                    it = headers.erase(it);
                else
                    ++it;
            }
            if (!m_ua.empty()) {
                headers.erase("User-Agent");
                headers.insert(std::make_pair("User-Agent", m_ua));
            }
            request->SetHeaderMap(headers);
        }

        // Only the page itself: a changed URL becomes a redirect, and page
        // resources can depend on their exact address.
        if (m_removeTrackers && request->GetResourceType() == RT_MAIN_FRAME
            && request->GetMethod() == "GET") {
            const std::string url = request->GetURL().ToString();
            const std::string clean = removeTrackingParameters(url);
            if (clean != url)
                request->SetURL(clean);
        }
        return RV_CONTINUE;
    }

private:
    // Never the page itself: whoever opens an address gets to see it.
    bool isAdOrTracker(const CefRefPtr<CefRequest>& request) const
    {
        const cef_resource_type_t type = request->GetResourceType();
        if (!adBlockerIsOn() || type == RT_MAIN_FRAME)
            return false;
        // A sandboxed frame's origin is "null"; its page speaks for it then.
        const std::string source = m_initiator.empty() || m_initiator == "null"
            ? request->GetFirstPartyForCookies().ToString() : m_initiator;
        const std::string url = request->GetURL().ToString();
        // Leaves Chromium's own pages and extensions alone.
        return isWebUrl(url) && isWebUrl(source)
            && adBlockerBlocks(url, source, adBlockType(type), request->GetMethod().ToString());
    }

    std::string m_ua;
    bool m_removeTrackers;
    bool m_keepClientHints;
    std::string m_initiator;
    IMPLEMENT_REFCOUNTING(PageRequestHandler);
};

// ---------------------------------------------------------------------------
// Windows Chromium opens by itself (Chrome style only).
//
// Orion's tabs are popup-type browsers to Chromium, so whenever it needs a
// normal, tabbed window it creates one: chrome.tabs.create from an extension's
// background page, and the "added to Chromium" confirmation after a Web Store
// install. EngineWindowClient keeps such a window invisible, opens its page in
// an Orion tab instead, and closes it.
//
// Popup windows an extension asks for (chrome.windows.create with type
// "popup", such as a wallet's or password manager's prompt) talk to the page
// that opened them, so they stay windows.
// ---------------------------------------------------------------------------

// All open browsers created by Chromium; closed at shutdown.
static std::vector<CefRefPtr<CefBrowser>> g_engine_browsers;
// Their windows that stay visible (extension popups).
static std::set<HWND> g_visible_engine_windows;

static void setWindowCloaked(HWND hwnd, bool cloaked)
{
    BOOL value = cloaked ? TRUE : FALSE;
    HRESULT hr = DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, &value, sizeof(value));
    if (FAILED(hr))
        orion::log_error("CEF: could not %s window %p (0x%08lx)", cloaked ? "hide" : "show", hwnd, hr);
}

// The Orion window the user was in last, among those of the wanted mode that
// have a page open; null when there is none.
static HWND lastUsedMainWindow(bool isPrivate)
{
    for (HWND hwnd = GetTopWindow(nullptr); hwnd; hwnd = GetWindow(hwnd, GW_HWNDNEXT)) {
        for (const auto& [_, entry] : g_browsers) {
            if (entry->mainWindowHwnd == hwnd && entry->isPrivate == isPrivate)
                return hwnd;
        }
    }
    return nullptr;
}

class EngineWindowClient : public CefClient,
                           public CefLifeSpanHandler,
                           public CefRequestHandler
{
public:
    CefRefPtr<CefLifeSpanHandler> GetLifeSpanHandler() override { return this; }
    CefRefPtr<CefRequestHandler>  GetRequestHandler()  override { return this; }

    void OnAfterCreated(CefRefPtr<CefBrowser> browser) override
    {
        ++g_live_browser_count;
        g_engine_browsers.push_back(browser);
        if (g_shutting_down) {
            browser->GetHost()->CloseBrowser(true);
            return;
        }
        // The browser isn't attached to its window yet, so neither the window
        // nor its kind is known, and Chromium shows it before returning to the
        // message loop. Hide every candidate now and sort them out after that.
        EnumThreadWindows(GetCurrentThreadId(), &EngineWindowClient::cloakCandidate,
                          reinterpret_cast<LPARAM>(this));
        CefPostTask(TID_UI, base::BindOnce(
            [](CefRefPtr<EngineWindowClient> client, CefRefPtr<CefBrowser> b) { client->identify(b); },
            CefRefPtr<EngineWindowClient>(this), browser));
    }

    void OnBeforeClose(CefRefPtr<CefBrowser> browser) override
    {
        --g_live_browser_count;
        std::erase_if(g_engine_browsers, [&browser](const auto& b) { return b->IsSame(browser); });
        std::erase_if(g_visible_engine_windows, [](HWND hwnd) { return !IsWindow(hwnd); });
        showOthers(nullptr);
    }

    bool OnBeforeBrowse(CefRefPtr<CefBrowser> browser,
                        CefRefPtr<CefFrame> frame,
                        CefRefPtr<CefRequest> request,
                        bool /*user_gesture*/,
                        bool /*is_redirect*/) override
    {
        if (g_shutting_down) return true;
        if (!frame->IsMain()) return false;
        identify(browser);
        if (!m_isTabbedWindow) return false;

        std::string url = request->GetURL().ToString();
        // Chromium's new tab page is only there to give the window a tab.
        if (!m_handedOver && !url.starts_with("chrome://newtab") && !url.starts_with("chrome://new-tab-page")
            && !url.starts_with("about:")) {
            m_handedOver = true;
            // Opening a tab creates a browser: not from inside this callback.
            CefPostTask(TID_UI, base::BindOnce(&EngineWindowClient::openInOrion,
                request->GetURL().ToWString(), isPrivate(browser)));
        }
        return true;
    }

private:
    static BOOL CALLBACK cloakCandidate(HWND hwnd, LPARAM param)
    {
        auto* self = reinterpret_cast<EngineWindowClient*>(param);
        wchar_t className[32] = {};
        GetClassNameW(hwnd, className, ARRAYSIZE(className));
        if (wcscmp(className, L"Chrome_WidgetWin_1") == 0
            && GetWindow(hwnd, GW_OWNER) == nullptr
            && (GetWindowLongW(hwnd, GWL_STYLE) & WS_CAPTION) == WS_CAPTION
            && !g_visible_engine_windows.contains(hwnd)) {
            setWindowCloaked(hwnd, true);
            self->m_cloaked.push_back(hwnd);
        }
        return TRUE;
    }

    static bool isPrivate(CefRefPtr<CefBrowser> browser)
    {
        return !browser->GetHost()->GetRequestContext()->IsSharingWith(CefRequestContext::GetGlobalContext());
    }

    static void openInOrion(std::wstring url, bool isPrivate)
    {
        if (g_shutting_down) return;
        orion::log_info("CEF: opening an extension's page in a tab — url='%ls'",
            isPrivate ? L"(private)" : url.c_str());
        if (auto cb = getOpenURLCallback())
            cb(lastUsedMainWindow(isPrivate), url.c_str(), OpenDisposition::NewForegroundTab, isPrivate ? 1 : 0);
    }

    // Shows the windows OnAfterCreated hid, except `keepHidden`.
    void showOthers(HWND keepHidden)
    {
        for (HWND hwnd : m_cloaked) {
            if (hwnd == keepHidden || !IsWindow(hwnd))
                continue;
            setWindowCloaked(hwnd, false);
            g_visible_engine_windows.insert(hwnd);
        }
        m_cloaked.clear();
    }

    void identify(CefRefPtr<CefBrowser> browser)
    {
        if (m_identified || g_shutting_down || !browser->IsValid()) return;
        m_identified = true;

        // Pinning a tab is a command only normal, tabbed windows have.
        static const int pinTab = cef_id_for_command_id_name("IDC_WINDOW_PIN_TAB");
        m_isTabbedWindow = pinTab > 0 && browser->GetHost()->CanExecuteChromeCommand(pinTab);
        HWND window = GetAncestor(browser->GetHost()->GetWindowHandle(), GA_ROOT);
        orion::log_info("CEF: Chromium opened a %s window — hwnd=%p",
            m_isTabbedWindow ? "tabbed" : "popup", window);
        if (!m_isTabbedWindow) {
            showOthers(nullptr);
            return;
        }

        showOthers(window);
        setWindowCloaked(window, true);
        if (GetForegroundWindow() == window) {
            if (HWND mainWindow = lastUsedMainWindow(isPrivate(browser)))
                SetForegroundWindow(mainWindow);
        }
        // Not at once: after an install Chromium still holds a plain pointer
        // to this window, for a dialog it opens a moment later.
        CefPostDelayedTask(TID_UI, base::BindOnce([](CefRefPtr<CefBrowser> b) {
            if (!g_shutting_down && b->IsValid())
                b->GetHost()->CloseBrowser(true);
        }, browser), 5000);
    }

    std::vector<HWND> m_cloaked;
    bool m_identified = false;
    bool m_isTabbedWindow = false;
    bool m_handedOver = false;

    IMPLEMENT_REFCOUNTING(EngineWindowClient);
};

static CefRefPtr<CefClient> createEngineWindowClient()
{
    return new EngineWindowClient();
}

// Whether a download is the package of an extension the Chrome Web Store page
// in `browser` is installing.
static bool isWebStorePackage(CefRefPtr<CefBrowser> browser, CefRefPtr<CefDownloadItem> item)
{
    if (browserRuntimeStyle() != CEF_RUNTIME_STYLE_CHROME || !browser)
        return false;
    return item->GetOriginalUrl().ToString().starts_with("https://clients2.google.com/service/update2/crx")
        && browser->GetMainFrame()->GetURL().ToString().starts_with("https://chromewebstore.google.com/");
}

// ---------------------------------------------------------------------------
// CefClient — routes CEF events to BrowserCallbacks.
// With external_message_pump, these fire on the WinUI thread directly.
// ---------------------------------------------------------------------------

// Maps CEF's window-open disposition (computed by Blink from the click's
// modifiers/button) to an OpenDisposition. Returns false for dispositions
// that should navigate the current view normally.
static bool toOpenDisposition(cef_window_open_disposition_t cefDisposition, int32_t& disposition)
{
    switch (cefDisposition) {
    case CEF_WOD_NEW_FOREGROUND_TAB: disposition = OpenDisposition::NewForegroundTab; return true;
    case CEF_WOD_NEW_BACKGROUND_TAB: disposition = OpenDisposition::NewBackgroundTab; return true;
    case CEF_WOD_NEW_WINDOW:         disposition = OpenDisposition::NewWindow;        return true;
    default: return false;
    }
}

// Keyboard routing shared by the page client and the DevTools client: app
// shortcuts work the same with focus inside DevTools as on the page.
// Reserved shortcuts (Ctrl+T, Ctrl+W, ...) fire before the engine sees the
// key so web content cannot override them; the rest reach C# only when the
// engine left the key unhandled.
static bool forwardReservedKey(const BrowserEntry& entry, const CefKeyEvent& event)
{
    if (g_shutting_down) return false;
    if (event.type != KEYEVENT_RAWKEYDOWN) return false;
    if (!entry.callbacks.reservedKeyEvent) return false;

    uint32_t vkCode = static_cast<uint32_t>(event.windows_key_code);
    uint32_t modifiers = toVirtualKeyModifiers(
        event.modifiers & EVENTFLAG_CONTROL_DOWN,
        event.modifiers & EVENTFLAG_ALT_DOWN,
        event.modifiers & EVENTFLAG_SHIFT_DOWN);
    return entry.callbacks.reservedKeyEvent(vkCode, modifiers) != 0;
}

static bool forwardUnhandledKey(const BrowserEntry& entry, const CefKeyEvent& event)
{
    if (g_shutting_down) return false;
    if (event.type != KEYEVENT_RAWKEYDOWN) return false;
    if (!entry.callbacks.unhandledKeyEvent) return false;

    uint32_t vkCode = static_cast<uint32_t>(event.windows_key_code);
    uint32_t modifiers = toVirtualKeyModifiers(
        event.modifiers & EVENTFLAG_CONTROL_DOWN,
        event.modifiers & EVENTFLAG_ALT_DOWN,
        event.modifiers & EVENTFLAG_SHIFT_DOWN);
    return entry.callbacks.unhandledKeyEvent(vkCode, modifiers) != 0;
}

class OrionCefClient : public CefClient,
                       public CefDisplayHandler,
                       public CefLoadHandler,
                       public CefLifeSpanHandler,
                       public CefKeyboardHandler,
                       public CefRequestHandler,
                       public CefDownloadHandler,
                       public CefContextMenuHandler,
                       public CefFindHandler,
                       public CefPermissionHandler,
                       public CefJSDialogHandler,
                       public CefCommandHandler
{
public:
    explicit OrionCefClient(std::shared_ptr<BrowserEntry> entry)
        : m_entry(std::move(entry))
    {}

    CefRefPtr<CefDisplayHandler>     GetDisplayHandler()     override { return this; }
    CefRefPtr<CefLoadHandler>        GetLoadHandler()        override { return this; }
    CefRefPtr<CefLifeSpanHandler>    GetLifeSpanHandler()    override { return this; }
    CefRefPtr<CefKeyboardHandler>    GetKeyboardHandler()    override { return this; }
    CefRefPtr<CefRequestHandler>     GetRequestHandler()     override { return this; }
    CefRefPtr<CefDownloadHandler>    GetDownloadHandler()    override { return this; }
    CefRefPtr<CefContextMenuHandler> GetContextMenuHandler() override { return this; }
    CefRefPtr<CefFindHandler>        GetFindHandler()        override { return this; }
    CefRefPtr<CefPermissionHandler>  GetPermissionHandler()  override { return this; }
    CefRefPtr<CefJSDialogHandler>    GetJSDialogHandler()    override { return this; }
    CefRefPtr<CefCommandHandler>     GetCommandHandler()     override { return this; }

    // CefCommandHandler (Chrome style only). A key that neither the page nor
    // Orion handled reaches Chrome's own shortcuts next, and those open
    // Chrome windows outside Orion (Ctrl+N, Ctrl+Shift+N, Ctrl+J, ...).
    // Orion's menus and shortcuts own all of these, so swallow them.
    bool OnChromeCommand(CefRefPtr<CefBrowser> /*browser*/, int command_id,
                         cef_window_open_disposition_t /*disposition*/) override
    {
        orion::log_info("CEF: ignored Chrome command %d", command_id);
        return true;
    }

    // CefJSDialogHandler — only beforeunload for now. CEF's default
    // beforeunload dialog cannot receive input in our foreign-HWND embedding,
    // and an unanswered dialog deadlocks the close path (destroyBrowserView
    // pumps until OnBeforeClose, which never comes). Auto-continue: the page
    // closes without a leave-site prompt. alert/confirm/prompt keep the CEF
    // default until a proper app-drawn dialog exists.
    // TODO: route JS dialogs (this one included) to a C# PopupDialog like
    // media permissions, so sites can warn about unsaved changes.
    bool OnBeforeUnloadDialog(CefRefPtr<CefBrowser> /*browser*/,
                              const CefString& /*message_text*/,
                              bool /*is_reload*/,
                              CefRefPtr<CefJSDialogCallback> callback) override
    {
        orion::log_info("CEF: beforeunload dialog auto-continued (leave-site prompts not supported yet)");
        callback->Continue(true, CefString());
        return true;
    }

    // CefPermissionHandler — getUserMedia / getDisplayMedia. Parks the
    // request and hands the decision to C#, which answers from the persisted
    // per-website setting or shows the consent prompt. Returning false uses
    // CEF's Alloy-style default (deny).
    bool OnRequestMediaAccessPermission(CefRefPtr<CefBrowser> browser,
                                        CefRefPtr<CefFrame> /*frame*/,
                                        const CefString& /*requesting_origin*/,
                                        uint32_t requested_permissions,
                                        CefRefPtr<CefMediaAccessCallback> callback) override
    {
        if (g_shutting_down) return false;
        if (!m_entry->callbacks.mediaAccessPermissionRequested) return false;

        // Decisions are keyed by the page (main frame) URL like orion-linux,
        // not the requesting frame's origin.
        std::wstring pageUrl = browser->GetMainFrame()->GetURL().ToWString();

        int64_t requestId = g_nextMediaRequestId++;
        g_pendingMediaRequests[requestId] = {callback, requested_permissions,
                                             browser->GetIdentifier()};
        m_entry->callbacks.mediaAccessPermissionRequested(
            pageUrl.c_str(), toWebMediaPermissions(requested_permissions), requestId);
        return true;
    }

    // CefFindHandler
    void OnFindResult(CefRefPtr<CefBrowser> /*browser*/,
                      int /*identifier*/, int count,
                      const CefRect& /*selectionRect*/,
                      int activeMatchOrdinal, bool finalUpdate) override
    {
        if (g_shutting_down) return;
        // Interim updates carry partial counts/ordinals while the renderer
        // is still scanning; report only the authoritative final one.
        if (!finalUpdate) return;
        if (m_entry->callbacks.findResult)
            m_entry->callbacks.findResult(count, activeMatchOrdinal);
    }

    // CefDisplayHandler
    void OnAddressChange(CefRefPtr<CefBrowser> /*browser*/,
                         CefRefPtr<CefFrame> frame,
                         const CefString& url) override
    {
        if (g_shutting_down) return;
        std::wstring wurl = url.ToWString();
        orion::log_info("CEF: OnAddressChange — url='%ls' isMain=%d hasCb=%d",
            logUrl(*m_entry, wurl), frame->IsMain() ? 1 : 0,
            m_entry->callbacks.activeURLChanged ? 1 : 0);
        if (frame->IsMain() && m_entry->callbacks.activeURLChanged) {
            // Don't update the address bar with internal URLs.
            if (wurl.starts_with(L"chrome-error://") || wurl.starts_with(L"data:"))
                return;
            m_entry->callbacks.activeURLChanged(wurl.c_str());
        }
    }

    void OnTitleChange(CefRefPtr<CefBrowser> /*browser*/,
                       const CefString& title) override
    {
        if (g_shutting_down) return;
        if (m_entry->errorPagePending) return;
        if (m_entry->callbacks.titleChanged) {
            std::wstring wtitle = title.ToWString();
            m_entry->callbacks.titleChanged(wtitle.c_str());
        }
    }

    // HTML5 element fullscreen. With Alloy style Blink grants the request
    // and sizes the content to the browser view on its own; this is a
    // notification, and the window/chrome transition happens in C#.
    void OnFullscreenModeChange(CefRefPtr<CefBrowser> /*browser*/,
                                bool fullscreen) override
    {
        if (g_shutting_down) return;
        m_entry->isElementFullscreen = fullscreen;
        if (m_entry->callbacks.elementFullscreenChanged)
            m_entry->callbacks.elementFullscreenChanged(fullscreen ? 1 : 0);
    }

    void OnFaviconURLChange(CefRefPtr<CefBrowser> browser,
                            const std::vector<CefString>& icon_urls) override
    {
        if (g_shutting_down) return;

        auto frame = browser->GetMainFrame();
        if (!m_entry->callbacks.faviconUrlChanged || icon_urls.empty() || !frame) return;

        std::wstring pageUrl = frame->GetURL().ToWString();
        std::wstring iconUrls;
        for (size_t i = 0; i < icon_urls.size(); i++) {
            if (i > 0) iconUrls += L'\n';
            iconUrls += icon_urls[i].ToWString();
        }
        m_entry->callbacks.faviconUrlChanged(pageUrl.c_str(), iconUrls.c_str());
    }

    bool OnConsoleMessage(CefRefPtr<CefBrowser> browser,
                          cef_log_severity_t /*level*/,
                          const CefString& message,
                          const CefString& /*source*/,
                          int /*line*/) override
    {
        static const std::string prefix = "__ORION_MSG__:";
        std::string msg = message.ToString();
        if (!msg.starts_with(prefix))
            return false;

        std::string rest = msg.substr(prefix.size());

        if (rest.starts_with("inputFocus:")) {
            std::string json = rest.substr(11);
            if (m_entry->callbacks.inputFocus)
                m_entry->callbacks.inputFocus(json.c_str());
        } else if (rest == "formSubmit") {
            scrapeCredentialsViaDevTools(browser);
        }
        return true;
    }

    void scrapeCredentialsViaDevTools(CefRefPtr<CefBrowser> browser)
    {
        if (!m_entry->callbacks.formSubmit) return;

        static std::string scrapeScript = orion::gtk::get_scrape_username_password_script();

        auto params = CefDictionaryValue::Create();
        params->SetString("expression", scrapeScript);
        params->SetBool("returnByValue", true);

        int msgId = m_entry->nextDevToolsMsgId++;
        browser->GetHost()->ExecuteDevToolsMethod(msgId, "Runtime.evaluate", params);
    }

    // CefLoadHandler
    void OnLoadingStateChange(CefRefPtr<CefBrowser> /*browser*/,
                              bool isLoading, bool canGoBack, bool canGoForward) override
    {
        if (g_shutting_down) return;
        if (m_entry->callbacks.loadingStateChanged) {
            m_entry->callbacks.loadingStateChanged(isLoading ? 1 : 0);
        }
        if (m_entry->callbacks.navigationStateChanged) {
            m_entry->callbacks.navigationStateChanged(canGoBack ? 1 : 0, canGoForward ? 1 : 0);
        }
    }

    void OnLoadStart(CefRefPtr<CefBrowser> /*browser*/,
                     CefRefPtr<CefFrame> frame,
                     CefLoadHandler::TransitionType) override
    {
        if (g_shutting_down) return;
        if (frame->IsMain() && m_entry->callbacks.progressChanged) {
            m_entry->callbacks.progressChanged(0.1);
        }
    }

    void OnLoadEnd(CefRefPtr<CefBrowser> browser,
                   CefRefPtr<CefFrame> frame, int) override
    {
        if (g_shutting_down) return;
        if (frame->IsMain()) {
            if (m_entry->errorPagePending) {
                // Only restore opacity for our data: URI page, not
                // for the chrome-error:// page that loads first.
                std::string url = frame->GetURL();
                if (url.starts_with("data:")) {
                    m_entry->errorPagePending = false;
                    HWND hwnd = browser->GetHost()->GetWindowHandle();
                    // Delay restoring opacity to let the GPU compositor
                    // render our error page before it becomes visible.
                    SetTimer(hwnd, reinterpret_cast<UINT_PTR>(hwnd), 500,
                        [](HWND h, UINT, UINT_PTR id, DWORD) {
                            KillTimer(h, id);
                            if (IsWindow(h))
                                SetLayeredWindowAttributes(h, 0, 255, LWA_ALPHA);
                        });
                }
            }
            if (m_entry->callbacks.progressChanged)
                m_entry->callbacks.progressChanged(1.0);

            injectAutofillScripts(frame);
        }
    }

    void OnLoadError(CefRefPtr<CefBrowser> browser,
                     CefRefPtr<CefFrame> frame,
                     ErrorCode errorCode,
                     const CefString& errorText,
                     const CefString& failedUrl) override
    {
        if (g_shutting_down) return;
        if (!frame->IsMain()) return;
        if (errorCode == ERR_ABORTED) return;
        if (!m_entry->callbacks.navigationError) return;

        int32_t category = ErrorCategory::Unknown;
        switch (errorCode) {
        case ERR_NAME_NOT_RESOLVED:
            category = ErrorCategory::DnsError; break;
        case ERR_CONNECTION_TIMED_OUT:
        case ERR_TIMED_OUT:
            category = ErrorCategory::Timeout; break;
        case ERR_CONNECTION_REFUSED:
            category = ErrorCategory::ConnectionRefused; break;
        case ERR_SSL_PROTOCOL_ERROR:
        case ERR_CERT_COMMON_NAME_INVALID:
        case ERR_CERT_DATE_INVALID:
        case ERR_CERT_AUTHORITY_INVALID:
        case ERR_SSL_VERSION_OR_CIPHER_MISMATCH:
            category = ErrorCategory::SslError; break;
        default:
            category = ErrorCategory::NetworkError; break;
        }

        std::wstring wUrl = failedUrl.ToWString();
        std::wstring wText = errorText.ToWString();
        wchar_t* html = m_entry->callbacks.navigationError(
            category, static_cast<int32_t>(errorCode),
            wUrl.c_str(), wText.c_str());
        if (html) {
            std::string utf8Html = narrow(html);
            CoTaskMemFree(html);
            // Make the HWND fully transparent so chrome-error:// is never
            // visible, then load our error page as a data: URI.
            // OnLoadEnd restores opacity once the data: page has rendered.
            HWND hwnd = browser->GetHost()->GetWindowHandle();
            SetLayeredWindowAttributes(hwnd, 0, 1, LWA_ALPHA);
            m_entry->errorPagePending = true;
            std::string dataUri = "data:text/html;base64," +
                CefURIEncode(CefBase64Encode(utf8Html.data(), utf8Html.size()), false).ToString();
            frame->LoadURL(dataUri);
        }
    }

    // CefLifeSpanHandler
    bool OnBeforePopup(CefRefPtr<CefBrowser> /*browser*/,
                       CefRefPtr<CefFrame> /*frame*/,
                       int /*popup_id*/,
                       const CefString& target_url,
                       const CefString& /*target_frame_name*/,
                       CefLifeSpanHandler::WindowOpenDisposition target_disposition,
                       bool user_gesture,
                       const CefPopupFeatures& popupFeatures,
                       CefWindowInfo& windowInfo,
                       CefRefPtr<CefClient>& client,
                       CefBrowserSettings& settings,
                       CefRefPtr<CefDictionaryValue>& /*extra_info*/,
                       bool* /*no_javascript_access*/) override
    {
        if (g_shutting_down) return true;
        orion::log_info("CEF: OnBeforePopup — target_url='%ls' disposition=%d isPopup=%d",
            logUrl(*m_entry, target_url.ToWString()), (int)target_disposition, popupFeatures.isPopup);

        // No features → open as a new standalone tab or window (no opener
        // link), honoring the disposition Blink computed from the click's
        // modifiers. Cancel the popup so CEF doesn't create a linked
        // browser, which would deadlock on CloseBrowser during shutdown.
        if (!popupFeatures.isPopup) {
            if (auto cb = getOpenURLCallback()) {
                int32_t disposition = OpenDisposition::NewForegroundTab;
                toOpenDisposition(target_disposition, disposition);
                cb(m_entry->mainWindowHwnd, target_url.ToWString().c_str(), disposition,
                   m_entry->isPrivate ? 1 : 0);
            }
            return true;
        }

        CreatePopupCallback createCb = getCreatePopupCallback();
        if (!createCb) return true;

        int32_t w  = popupFeatures.widthSet  ? popupFeatures.width  : 800;
        int32_t h  = popupFeatures.heightSet ? popupFeatures.height : 600;
        int32_t px = popupFeatures.xSet      ? popupFeatures.x      : -1;
        int32_t py = popupFeatures.ySet      ? popupFeatures.y      : -1;

        HWND originatingHwnd = m_entry->mainWindowHwnd;

        PopupCreateResult result = createCb(w, h, px, py, 1, 1,
            1, user_gesture ? 1 : 0, m_entry->isPrivate ? 1 : 0,
            originatingHwnd, target_url.ToWString().c_str());
        if (!result.parentHwnd) return true;

        auto popupEntry = std::make_shared<BrowserEntry>();
        g_pending_popup_entries.push_back(popupEntry);
        popupEntry->callbacks = result.callbacks;
        popupEntry->popupParentHwnd = result.parentHwnd;
        popupEntry->isPrivate = m_entry->isPrivate;
        // Inherit the opener's profile (download folder and settings) and its
        // main window, so the popup's own link and popup requests route to
        // that window, through any depth of nested popups.
        popupEntry->profileId = m_entry->profileId;
        popupEntry->mainWindowHwnd = m_entry->mainWindowHwnd;

        windowInfo.SetAsChild(result.parentHwnd, CefRect(0, 0, 800, 600));
        windowInfo.runtime_style = browserRuntimeStyle();
        client = new OrionCefClient(popupEntry);

        orion::log_info("CEF: OnBeforePopup — SetAsChild parentHwnd=%p", result.parentHwnd);
        return false;
    }

    void OnAfterCreated(CefRefPtr<CefBrowser> browser) override
    {
        ++g_live_browser_count;
        m_entry->browser = browser;

        // Creation that completes after shutdown began (popup creation is
        // async): close immediately so the shutdown pump can drain to zero.
        if (g_shutting_down) {
            m_entry->closeInitiated = true;
            browser->GetHost()->CloseBrowser(true);
            destroyBrowserWindow(browser->GetHost()->GetWindowHandle());
            return;
        }

        m_entry->devToolsRegistration =
            browser->GetHost()->AddDevToolsMessageObserver(
                new OrionDevToolsObserver(m_entry));

        applyColorSchemeOverride(browser);
        if (!m_entry->customUserAgent.empty())
            applyUserAgentOverride(*m_entry);

        if (m_entry->popupParentHwnd) {
            std::erase_if(g_pending_popup_entries, [this](const std::weak_ptr<BrowserEntry>& p) {
                auto e = p.lock();
                return !e || e == m_entry;
            });
            HWND hwnd = browser->GetHost()->GetWindowHandle();
            g_browsers[hwnd] = m_entry;
            if (m_entry->isPrivate)
                ++g_private_view_count;
            orion::log_info("CEF: OnAfterCreated (popup) — hwnd=%p parent=%p",
                hwnd, m_entry->popupParentHwnd);
            auto readyCb = getPopupReadyCallback();
            if (!readyCb || !readyCb(m_entry->popupParentHwnd, hwnd)) {
                // No host took the popup (its window closed before CEF
                // finished creating it): nothing owns this view, and a
                // private one would keep the private session alive. Tear it
                // down once this callback has returned.
                orion::log_info("CEF: OnAfterCreated (popup) — no host, closing hwnd=%p", hwnd);
                CefPostTask(TID_UI, base::BindOnce([](HWND h) { destroyBrowserView(h); }, hwnd));
            }
        }
    }

    // Alloy style only; OnBeforeClose covers Chrome style.
    bool DoClose(CefRefPtr<CefBrowser> /*browser*/) override
    {
        // Page-initiated close (window.close()) the page was allowed to
        // make: C# closes the hosting tab or popup window, and that close
        // path funnels back through destroyBrowserView, which completes the
        // browser's destruction.
        if (!m_entry->closeInitiated && m_entry->callbacks.closeRequested)
            m_entry->callbacks.closeRequested();
        // Returning false would make CEF post WM_CLOSE to the browser HWND's
        // top-level ancestor — the WinUI window (CloseHostWindow uses
        // GetAncestor(GA_ROOT)). Return true instead; the close call sites
        // (destroyBrowserView, cleanBrowserEngine) destroy the browser HWND,
        // which is what lets destruction proceed to OnBeforeClose.
        return true;
    }

    void OnBeforeClose(CefRefPtr<CefBrowser> /*browser*/) override
    {
        m_entry->browser = nullptr;
        --g_live_browser_count;
        // Chrome style never calls DoClose: a page's own window.close() (a
        // sign-in popup finishing) destroys the browser straight away and
        // shows up only here, so close the hosting tab or popup window now.
        if (browserRuntimeStyle() == CEF_RUNTIME_STYLE_CHROME && !g_shutting_down
            && !m_entry->closeInitiated && m_entry->callbacks.closeRequested)
            m_entry->callbacks.closeRequested();
    }

    // CefKeyboardHandler — fires BEFORE CEF/page handle the key.
    // Esc during element fullscreen is handled by C# via reservedKeyEvent
    // (gated by prevent_escape_from_exiting_fullscreen); with Alloy style
    // exiting on Esc is the client's job, done via RequestExitElementFullscreen.
    bool OnPreKeyEvent(CefRefPtr<CefBrowser> /*browser*/,
                       const CefKeyEvent& event,
                       CefEventHandle /*os_event*/,
                       bool* /*is_keyboard_shortcut*/) override
    {
        return forwardReservedKey(*m_entry, event);
    }

    // Fallback for non-reserved keys the page didn't handle.
    bool OnKeyEvent(CefRefPtr<CefBrowser> /*browser*/,
                    const CefKeyEvent& event,
                    CefEventHandle /*os_event*/) override
    {
        return forwardUnhandledKey(*m_entry, event);
    }

    // CefRequestHandler — navigations the user directed away from the
    // current tab: middle-click, Ctrl+click, Shift+click on links.
    bool OnOpenURLFromTab(CefRefPtr<CefBrowser> /*browser*/,
                          CefRefPtr<CefFrame> /*frame*/,
                          const CefString& target_url,
                          CefRequestHandler::WindowOpenDisposition target_disposition,
                          bool /*user_gesture*/) override
    {
        if (g_shutting_down) return false;

        int32_t disposition;
        if (!toOpenDisposition(target_disposition, disposition))
            return false;
        auto cb = getOpenURLCallback();
        if (!cb)
            return false;

        orion::log_info("CEF: OnOpenURLFromTab — url='%ls' disposition=%d",
            logUrl(*m_entry, target_url.ToWString()), (int)target_disposition);
        cb(m_entry->mainWindowHwnd, target_url.ToWString().c_str(), disposition,
           m_entry->isPrivate ? 1 : 0);
        return true;
    }

    // CefRequestHandler — HTTP auth challenge (401 / 407). Called on the IO
    // thread — the only BrowserCallbacks source that is: park the callback
    // and marshal to the UI thread, where all callbacks into C# must run.
    // C# shows a credentials dialog and resolves via RespondToAuthCredentials.
    bool GetAuthCredentials(CefRefPtr<CefBrowser> browser,
                            const CefString& /*origin_url*/,
                            bool isProxy,
                            const CefString& host,
                            int port,
                            const CefString& realm,
                            const CefString& /*scheme*/,
                            CefRefPtr<CefAuthCallback> callback) override
    {
        if (g_shutting_down || !m_entry->callbacks.authCredentialsRequested)
            return false;  // cancel: no UI to ask

        CefPostTask(TID_UI, base::BindOnce(
            [](std::shared_ptr<BrowserEntry> entry, CefRefPtr<CefAuthCallback> callback,
               int browserId, std::wstring host, int32_t port, bool isProxy,
               std::wstring realm)
            {
                // closeInitiated covers the gap between destroyBrowserView's
                // sweep and OnBeforeClose nulling entry->browser: a challenge
                // posted just before the close would otherwise park a fresh
                // entry and raise a dialog for the closed view.
                if (g_shutting_down || !entry->browser || entry->closeInitiated) {
                    callback->Cancel();
                    return;
                }
                int64_t requestId = g_nextAuthRequestId++;
                g_pendingAuthRequests[requestId] = { callback, browserId };
                orion::log_info("CEF: auth challenge from %ls:%d (proxy=%d) — request %lld",
                    logUrl(*entry, host), port, isProxy ? 1 : 0, (long long)requestId);
                entry->callbacks.authCredentialsRequested(
                    host.c_str(), port, isProxy ? 1 : 0, realm.c_str(), requestId);
            },
            m_entry, callback, browser->GetIdentifier(),
            host.ToWString(), static_cast<int32_t>(port), isProxy, realm.ToWString()));
        return true;
    }

    // CefRequestHandler — render process crash notification
    void OnRenderProcessTerminated(CefRefPtr<CefBrowser> /*browser*/,
                                   TerminationStatus status,
                                   int /*error_code*/,
                                   const CefString& /*error_string*/) override
    {
        if (g_shutting_down) return;
        const char* reasonStr = "Unknown";
        switch (status) {
        case TS_ABNORMAL_TERMINATION: reasonStr = "AbnormalTermination"; break;
        case TS_PROCESS_WAS_KILLED:   reasonStr = "ProcessWasKilled"; break;
        case TS_PROCESS_CRASHED:      reasonStr = "ProcessCrashed"; break;
        case TS_PROCESS_OOM:          reasonStr = "OutOfMemory"; break;
        case TS_LAUNCH_FAILED:        reasonStr = "LaunchFailed"; break;
        }
        if (m_entry->callbacks.webProcessTerminated)
            m_entry->callbacks.webProcessTerminated("CEF Renderer", static_cast<uint32_t>(status), reasonStr);
    }

    CefRefPtr<CefResourceRequestHandler> GetResourceRequestHandler(
        CefRefPtr<CefBrowser>, CefRefPtr<CefFrame>,
        CefRefPtr<CefRequest>, bool, bool,
        const CefString& request_initiator, bool&) override
    {
        // Runs on CEF's IO thread.
        const int32_t mode = g_remove_trackers_mode.load();
        const bool removeTrackers = mode == PrivacyOptions::RemoveTrackersAlways
            || (mode == PrivacyOptions::RemoveTrackersInPrivate && m_entry->isPrivate);
        // In Chrome-extensions mode with no custom UA, pages see Chromium's
        // own UA and client hints, which agree with each other: the Chrome
        // Web Store reads them to decide whether it can install here.
        const bool ownUserAgent = browserRuntimeStyle() == CEF_RUNTIME_STYLE_CHROME
            && m_entry->customUserAgent.empty();
        if (ownUserAgent && !removeTrackers && !adBlockerIsOn())
            return nullptr;
        return new PageRequestHandler(m_entry->customUserAgent, removeTrackers, ownUserAgent,
                                      request_initiator.ToString());
    }


    // CefDownloadHandler
    bool OnBeforeDownload(CefRefPtr<CefBrowser> /*browser*/,
                          CefRefPtr<CefDownloadItem> download_item,
                          const CefString& suggested_name,
                          CefRefPtr<CefBeforeDownloadCallback> callback) override
    {
        // Pending restarts are regular downloads, matched by URL only: a
        // private download of the same URL must not claim one.
        PendingRestart restart{};
        if (!m_entry->isPrivate)
            restart = bridgeConsumePendingRestart(download_item->GetOriginalUrl().ToString());
        if (restart.downloadId > 0) {
            m_cefDownloadMap[download_item->GetId()] = restart.downloadId;
            callback->Continue(widen(restart.filePath), false);
            return true;
        }

        // The package of an extension being installed is Chromium's own
        // business: it picks the place, installs the file and deletes it.
        // Never ask the user for a location or list it as a download.
        if (isWebStorePackage(m_entry->browser, download_item)) {
            m_webStorePackages.insert(download_item->GetId());
            return false;
        }

        std::wstring folderPath;
        if (!bridgeGetDownloadFolder(m_entry->profileId, folderPath))
            return false;

        bool askUser = bridgeShouldAskDownloadLocation(m_entry->profileId);

        std::wstring filename = suggested_name.ToWString();
        auto destPath = folderPath + L"\\" + filename;
        if (!askUser) {
            for (int i = 1; i < 100; i++) {
                DWORD attrs = GetFileAttributesW(destPath.c_str());
                if (attrs == INVALID_FILE_ATTRIBUTES)
                    break;
                auto dotPos = filename.rfind(L'.');
                if (dotPos != std::wstring::npos && dotPos > 0)
                    destPath = folderPath + L"\\" + filename.substr(0, dotPos)
                        + L"(" + std::to_wstring(i) + L")"
                        + filename.substr(dotPos);
                else
                    destPath = folderPath + L"\\" + filename + L"(" + std::to_wstring(i) + L")";
            }
        }

        if (askUser) {
            callback->Continue(destPath, true);
            return true;
        }

        // A private download saves the file but is never recorded in the
        // profile's download history (name, location, source URL).
        if (m_entry->isPrivate) {
            callback->Continue(destPath, false);
            return true;
        }

        int64_t totalSize = download_item->GetTotalBytes();
        if (totalSize < 0) totalSize = 0;

        int64_t dbId = bridgeCreateDownload(
            m_entry->profileId, narrow(filename), narrow(destPath),
            download_item->GetOriginalUrl().ToString(), totalSize);
        if (dbId > 0)
            m_cefDownloadMap[download_item->GetId()] = dbId;

        callback->Continue(destPath, false);
        return true;
    }

    void OnDownloadUpdated(CefRefPtr<CefBrowser> /*browser*/,
                           CefRefPtr<CefDownloadItem> download_item,
                           CefRefPtr<CefDownloadItemCallback> callback) override
    {
        // Private downloads have no history record to update (or create, in
        // "ask" mode).
        if (m_entry->isPrivate)
            return;
        if (m_webStorePackages.contains(download_item->GetId()))
            return;

        auto it = m_cefDownloadMap.find(download_item->GetId());
        if (it == m_cefDownloadMap.end()) {
            // "Ask" mode: DB entry deferred until user picks a location via CEF's save dialog.
            auto fullPath = download_item->GetFullPath().ToString();
            if (fullPath.empty())
                return;
            auto filename = fullPath;
            auto sep = filename.rfind('\\');
            if (sep != std::string::npos)
                filename = filename.substr(sep + 1);
            int64_t totalSize = download_item->GetTotalBytes();
            if (totalSize < 0) totalSize = 0;
            int64_t dbId = bridgeCreateDownload(
                m_entry->profileId, filename, fullPath,
                download_item->GetOriginalUrl().ToString(), totalSize);
            if (dbId <= 0)
                return;
            m_cefDownloadMap[download_item->GetId()] = dbId;
            it = m_cefDownloadMap.find(download_item->GetId());
        }
        int64_t dbId = it->second;

        if (download_item->IsComplete()) {
            bridgeUnregisterCancelHandler(dbId);
            int64_t finalSize = download_item->GetReceivedBytes();
            bridgeFinishDownload(dbId, finalSize);
            m_cefDownloadMap.erase(it);
        } else if (download_item->IsCanceled()) {
            bridgeUnregisterCancelHandler(dbId);
            m_cefDownloadMap.erase(it);
        } else if (download_item->IsInterrupted()) {
            bridgeUnregisterCancelHandler(dbId);
            bridgeFailDownload(dbId);
            m_cefDownloadMap.erase(it);
        } else if (download_item->IsInProgress()) {
            bridgeRegisterCancelHandler(dbId, [callback]() {
                callback->Cancel();
            });
            int64_t received = download_item->GetReceivedBytes();
            int64_t total = download_item->GetTotalBytes();
            if (total < 0) total = 0;
            bridgeUpdateDownloadProgress(dbId, received, total);
        }
    }

    // Context menu: the app draws its own menu (WinUI flyout). Snapshot the
    // params (CEF forbids keeping params/model refs past this call), ask C#
    // to show a menu, and cancel the CEF-side menu — commands run later via
    // executeContextMenuCommand, so nothing stays pending.
    bool RunContextMenu(CefRefPtr<CefBrowser> browser,
                        CefRefPtr<CefFrame> /*frame*/,
                        CefRefPtr<CefContextMenuParams> params,
                        CefRefPtr<CefMenuModel> /*model*/,
                        CefRefPtr<CefRunContextMenuCallback> callback) override
    {
        if (g_shutting_down) return false;
        if (!m_entry->callbacks.contextMenuRequested) return false;

        // The pass-through casts below rely on our wire enums matching CEF's.
        static_assert(WebContextMenuTypeFlagsPage == int(CM_TYPEFLAG_PAGE)
            && WebContextMenuTypeFlagsFrame == int(CM_TYPEFLAG_FRAME)
            && WebContextMenuTypeFlagsLink == int(CM_TYPEFLAG_LINK)
            && WebContextMenuTypeFlagsMedia == int(CM_TYPEFLAG_MEDIA)
            && WebContextMenuTypeFlagsSelection == int(CM_TYPEFLAG_SELECTION)
            && WebContextMenuTypeFlagsEditable == int(CM_TYPEFLAG_EDITABLE));
        static_assert(WebContextMenuEditFlagsCanUndo == int(CM_EDITFLAG_CAN_UNDO)
            && WebContextMenuEditFlagsCanRedo == int(CM_EDITFLAG_CAN_REDO)
            && WebContextMenuEditFlagsCanCut == int(CM_EDITFLAG_CAN_CUT)
            && WebContextMenuEditFlagsCanCopy == int(CM_EDITFLAG_CAN_COPY)
            && WebContextMenuEditFlagsCanPaste == int(CM_EDITFLAG_CAN_PASTE)
            && WebContextMenuEditFlagsCanDelete == int(CM_EDITFLAG_CAN_DELETE)
            && WebContextMenuEditFlagsCanSelectAll == int(CM_EDITFLAG_CAN_SELECT_ALL));
        static_assert(WebContextMenuMediaTypeImage == int(CM_MEDIATYPE_IMAGE)
            && WebContextMenuMediaTypeVideo == int(CM_MEDIATYPE_VIDEO)
            && WebContextMenuMediaTypeAudio == int(CM_MEDIATYPE_AUDIO)
            && WebContextMenuMediaTypeCanvas == int(CM_MEDIATYPE_CANVAS)
            && WebContextMenuMediaTypeFile == int(CM_MEDIATYPE_FILE)
            && WebContextMenuMediaTypePlugin == int(CM_MEDIATYPE_PLUGIN));

        // These strings back the request's borrowed pointers for the
        // duration of the callback.
        std::string linkUrl = params->GetLinkUrl().ToString();
        std::string unfilteredLinkUrl = params->GetUnfilteredLinkUrl().ToString();
        std::string sourceUrl = params->GetSourceUrl().ToString();
        std::string pageUrl = params->GetPageUrl().ToString();
        std::string selectionText = params->GetSelectionText().ToString();
        std::string linkText = params->GetTitleText().ToString();

        ContextMenuRequest req = {};
        req.x = params->GetXCoord();
        req.y = params->GetYCoord();
        req.typeFlags = uint32_t(params->GetTypeFlags());
        req.editFlags = uint32_t(params->GetEditStateFlags()) & 0x7F;  // only the bits we define
        req.mediaType = int32_t(params->GetMediaType());
        req.hasImageContents = params->HasImageContents() ? 1 : 0;
        req.canGoBack = browser->CanGoBack() ? 1 : 0;
        req.canGoForward = browser->CanGoForward() ? 1 : 0;
        req.canPrint = 1;
        req.linkUrl = linkUrl.c_str();
        req.unfilteredLinkUrl = unfilteredLinkUrl.c_str();
        req.sourceUrl = sourceUrl.c_str();
        req.pageUrl = pageUrl.c_str();
        req.selectionText = selectionText.c_str();
        req.linkText = linkText.c_str();

        if (!m_entry->callbacks.contextMenuRequested(&req))
            return false;

        callback->Cancel();
        return true;
    }

protected:
    std::shared_ptr<BrowserEntry> m_entry;

private:
    std::unordered_map<uint32_t, int64_t> m_cefDownloadMap;
    std::set<uint32_t> m_webStorePackages;  // downloads left to Chromium's installer

    IMPLEMENT_REFCOUNTING(OrionCefClient);
};

// ---------------------------------------------------------------------------
// ---------------------------------------------------------------------------
// Chrome extensions in Orion's toolbar. CEF has no API for them, so the list
// comes from the profile preference Chromium keeps it in, and a popup page is
// shown in a small window of our own. That window is an Alloy-style browser on
// purpose: Chromium doesn't count those as windows, so when the popup asks for
// "the current tab" it gets the page the user is on, not itself.
// ---------------------------------------------------------------------------

static CefRefPtr<CefBrowser> g_extension_popup;
static std::string g_extension_popup_url;
static ULONGLONG g_extension_popup_closed_at = 0;

static void closeExtensionPopup()
{
    CefRefPtr<CefBrowser> popup = g_extension_popup;
    if (!popup)
        return;
    g_extension_popup = nullptr;
    g_extension_popup_closed_at = GetTickCount64();
    HWND hwnd = popup->GetHost()->GetWindowHandle();
    popup->GetHost()->CloseBrowser(true);
    if (hwnd && IsWindow(hwnd))
        DestroyWindow(hwnd);
}

class ExtensionPopupClient : public OrionCefClient
{
public:
    ExtensionPopupClient(std::shared_ptr<BrowserEntry> entry, POINT anchor)
        : OrionCefClient(std::move(entry)), m_anchor(anchor)
    {}

    void OnAfterCreated(CefRefPtr<CefBrowser> browser) override
    {
        OrionCefClient::OnAfterCreated(browser);
        if (g_shutting_down) return;
        // Two quick clicks can both get here: keep only the newest.
        closeExtensionPopup();
        g_extension_popup = browser;
        HWND hwnd = browser->GetHost()->GetWindowHandle();
        SetWindowSubclass(hwnd, &ExtensionPopupClient::windowProc, 0, 0);
        DWM_WINDOW_CORNER_PREFERENCE corners = DWMWCP_ROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, &corners, sizeof(corners));
        // Chrome's own limits for an extension popup.
        browser->GetHost()->SetAutoResizeEnabled(true, CefSize(25, 25), CefSize(800, 600));
    }

    bool OnAutoResize(CefRefPtr<CefBrowser> browser, const CefSize& size) override
    {
        HWND hwnd = browser->GetHost()->GetWindowHandle();
        if (g_shutting_down || !hwnd) return true;

        int dpi = static_cast<int>(GetDpiForWindow(hwnd));
        int width = MulDiv(size.width, dpi, 96);
        int height = MulDiv(size.height, dpi, 96);
        // Right edge under the button's, kept on the button's monitor.
        MONITORINFO monitor = { sizeof(monitor) };
        GetMonitorInfoW(MonitorFromPoint(m_anchor, MONITOR_DEFAULTTONEAREST), &monitor);
        const RECT& area = monitor.rcWork;
        int x = (std::max)(area.left, (std::min)(m_anchor.x, area.right) - width);
        int y = (std::max)(area.top, (std::min)(m_anchor.y, area.bottom - height));
        SetWindowPos(hwnd, nullptr, x, y, width, height, SWP_NOZORDER | SWP_NOACTIVATE);
        return true;
    }

    void OnLoadEnd(CefRefPtr<CefBrowser> browser, CefRefPtr<CefFrame> frame, int status) override
    {
        OrionCefClient::OnLoadEnd(browser, frame, status);
        if (g_shutting_down || !frame->IsMain() || m_shown) return;
        m_shown = true;
        // A layered window stays invisible until its opacity is set, so the
        // empty window never flashes while the page loads.
        HWND hwnd = browser->GetHost()->GetWindowHandle();
        SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
        SetForegroundWindow(hwnd);
        browser->GetHost()->SetFocus(true);
    }

    // Links and new windows go to tabs in the main window.
    bool OnBeforePopup(CefRefPtr<CefBrowser> /*browser*/,
                       CefRefPtr<CefFrame> /*frame*/,
                       int /*popup_id*/,
                       const CefString& target_url,
                       const CefString& /*target_frame_name*/,
                       CefLifeSpanHandler::WindowOpenDisposition target_disposition,
                       bool /*user_gesture*/,
                       const CefPopupFeatures& /*popupFeatures*/,
                       CefWindowInfo& /*windowInfo*/,
                       CefRefPtr<CefClient>& /*client*/,
                       CefBrowserSettings& /*settings*/,
                       CefRefPtr<CefDictionaryValue>& /*extra_info*/,
                       bool* /*no_javascript_access*/) override
    {
        if (g_shutting_down) return true;
        if (auto cb = getOpenURLCallback()) {
            int32_t disposition = OpenDisposition::NewForegroundTab;
            toOpenDisposition(target_disposition, disposition);
            cb(m_entry->mainWindowHwnd, target_url.ToWString().c_str(), disposition, 0);
        }
        return true;
    }

    bool OnKeyEvent(CefRefPtr<CefBrowser> /*browser*/,
                    const CefKeyEvent& event,
                    CefEventHandle /*os_event*/) override
    {
        if (event.type != KEYEVENT_RAWKEYDOWN || event.windows_key_code != VK_ESCAPE)
            return false;
        CefPostTask(TID_UI, base::BindOnce(&closeExtensionPopup));
        return true;
    }

    // The page closed itself: let CEF destroy the window.
    bool DoClose(CefRefPtr<CefBrowser> /*browser*/) override { return false; }

    void OnBeforeClose(CefRefPtr<CefBrowser> browser) override
    {
        if (g_extension_popup && g_extension_popup->IsSame(browser)) {
            g_extension_popup = nullptr;
            g_extension_popup_closed_at = GetTickCount64();
        }
        OrionCefClient::OnBeforeClose(browser);
    }

private:
    static LRESULT CALLBACK windowProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam,
                                       UINT_PTR id, DWORD_PTR /*data*/)
    {
        if (msg == WM_ACTIVATE && LOWORD(wParam) == WA_INACTIVE) {
            // Stay open for a dialog the popup itself opened.
            HWND next = reinterpret_cast<HWND>(lParam);
            while (next && next != hwnd)
                next = GetWindow(next, GW_OWNER);
            if (!next) {
                CefPostTask(TID_UI, base::BindOnce([](HWND h) {
                    if (g_extension_popup && g_extension_popup->GetHost()->GetWindowHandle() == h)
                        closeExtensionPopup();
                }, hwnd));
            }
        } else if (msg == WM_NCDESTROY) {
            RemoveWindowSubclass(hwnd, &ExtensionPopupClient::windowProc, id);
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    const POINT m_anchor;
    bool m_shown = false;
};

void showExtensionPopup(HWND mainWindowHwnd, const char* url, int32_t right, int32_t bottom)
{
    if (!g_cef_initialized || g_shutting_down || !url || browserRuntimeStyle() != CEF_RUNTIME_STYLE_CHROME)
        return;
    // Pressing the button of an open popup took its focus and closed it: the
    // click that follows must not open it again.
    if (g_extension_popup_url == url && GetTickCount64() - g_extension_popup_closed_at < 400)
        return;
    closeExtensionPopup();
    g_extension_popup_url = url;

    auto entry = std::make_shared<BrowserEntry>();
    entry->mainWindowHwnd = mainWindowHwnd;
    entry->profileId = g_cef_profile_id;

    CefWindowInfo windowInfo;
    windowInfo.SetAsPopup(mainWindowHwnd, CefString());
    windowInfo.style = WS_POPUP | WS_CLIPCHILDREN | WS_CLIPSIBLINGS | WS_VISIBLE;
    windowInfo.ex_style = WS_EX_TOOLWINDOW | WS_EX_LAYERED;
    windowInfo.bounds = CefRect(right - 320, bottom, 320, 200);
    windowInfo.runtime_style = CEF_RUNTIME_STYLE_ALLOY;
    if (!CefBrowserHost::CreateBrowser(windowInfo, new ExtensionPopupClient(entry, POINT{ right, bottom }),
            url, CefBrowserSettings(), nullptr, nullptr))
        orion::log_error("CEF: could not open the extension popup");
}

static constexpr const char* kExtensionsPreference = "extensions.settings";
static ChromeExtensionsChangedCallback g_chromeExtensionsChanged = nullptr;
static CefRefPtr<CefRegistration> g_extensions_observer;

std::string getChromeExtensions()
{
    if (!g_cef_initialized || browserRuntimeStyle() != CEF_RUNTIME_STYLE_CHROME)
        return "[]";
    CefRefPtr<CefValue> preference =
        CefRequestContext::GetGlobalContext()->GetPreference(kExtensionsPreference);
    if (!preference || preference->GetType() != VTYPE_DICTIONARY)
        return "[]";

    // Paths are relative to the profile's extension folder; an unpacked
    // extension has an absolute one.
    const std::filesystem::path root =
        getProfileDataPath(g_cef_profile_id, EngineId::Blink) / "Default" / "Extensions";
    CefRefPtr<CefListValue> result = CefListValue::Create();
    CefRefPtr<CefDictionaryValue> extensions = preference->GetDictionary();
    CefDictionaryValue::KeyList ids;
    extensions->GetKeys(ids);
    for (const CefString& id : ids) {
        if (extensions->GetType(id) != VTYPE_DICTIONARY)
            continue;
        CefRefPtr<CefDictionaryValue> extension = extensions->GetDictionary(id);
        // extensions::mojom::ManifestLocation: the ones built into Chromium.
        constexpr int kComponent = 5, kExternalComponent = 10;
        int location = extension->GetInt("location");
        if (location <= 0 || location == kComponent || location == kExternalComponent
            || extension->GetType("path") != VTYPE_STRING)
            continue;

        CefRefPtr<CefListValue> disableReasons = extension->GetType("disable_reasons") == VTYPE_LIST
            ? extension->GetList("disable_reasons") : nullptr;
        CefRefPtr<CefDictionaryValue> item = CefDictionaryValue::Create();
        item->SetString("id", id);
        // Appending an absolute path replaces the root.
        item->SetString("path", (root / extension->GetString("path").ToWString()).wstring());
        item->SetBool("enabled", !disableReasons || disableReasons->GetSize() == 0);
        result->SetDictionary(result->GetSize(), item);
    }
    CefRefPtr<CefValue> value = CefValue::Create();
    value->SetList(result);
    return CefWriteJSON(value, JSON_WRITER_DEFAULT).ToString();
}

void setChromeExtensionsChangedCallback(ChromeExtensionsChangedCallback cb)
{
    g_chromeExtensionsChanged = cb;
}

// Chromium writes this preference often (update pings, permissions), and
// several times during an install: report only a different list, once settled.
class ExtensionsObserver : public CefPreferenceObserver
{
public:
    void OnPreferenceChanged(const CefString& /*name*/) override { scheduleCheck(); }

    void scheduleCheck()
    {
        if (m_checkPending) return;
        m_checkPending = true;
        CefPostDelayedTask(TID_UI, base::BindOnce(
            [](CefRefPtr<ExtensionsObserver> self) { self->check(); }, CefRefPtr<ExtensionsObserver>(this)), 500);
    }

private:
    void check()
    {
        m_checkPending = false;
        if (g_shutting_down) return;
        std::string extensions = getChromeExtensions();
        if (extensions == m_last) return;
        m_last = std::move(extensions);
        if (g_chromeExtensionsChanged)
            g_chromeExtensionsChanged();
    }

    std::string m_last = "[]";
    bool m_checkPending = false;

    IMPLEMENT_REFCOUNTING(ExtensionsObserver);
};

static void observeChromeExtensions()
{
    if (browserRuntimeStyle() != CEF_RUNTIME_STYLE_CHROME)
        return;
    CefRefPtr<ExtensionsObserver> observer = new ExtensionsObserver();
    g_extensions_observer =
        CefRequestContext::GetGlobalContext()->AddPreferenceObserver(kExtensionsPreference, observer);
    observer->scheduleCheck();
}

// DevTools frontend browser client. CEF forces can_dock off for its
// browsers, so the frontend runs undocked-style — no dock or close controls
// of its own — inside a child HWND that C# hosts in its DevTools pane beside
// the inspected view. Lifetime is reported through the inspected view's
// devToolsViewChanged callback.
// ---------------------------------------------------------------------------

class OrionDevToolsClient : public CefClient,
                            public CefLifeSpanHandler,
                            public CefKeyboardHandler
{
public:
    explicit OrionDevToolsClient(std::shared_ptr<BrowserEntry> entry)
        : m_entry(std::move(entry))
    {}

    CefRefPtr<CefLifeSpanHandler> GetLifeSpanHandler() override { return this; }
    CefRefPtr<CefKeyboardHandler> GetKeyboardHandler() override { return this; }

    void OnAfterCreated(CefRefPtr<CefBrowser> browser) override
    {
        ++g_live_browser_count;
        m_entry->devToolsBrowser = browser;
        applyColorSchemeOverride(browser);
        if (g_shutting_down) return;

        HWND hwnd = browser->GetHost()->GetWindowHandle();
        if (!hwnd) {
            orion::log_error("CEF: DevTools browser created without a window handle");
            return;
        }
        orion::log_info("CEF: DevTools created — hwnd=%p", hwnd);
        if (m_entry->callbacks.devToolsViewChanged)
            m_entry->callbacks.devToolsViewChanged(hwnd);
    }

    void OnBeforeClose(CefRefPtr<CefBrowser> /*browser*/) override
    {
        --g_live_browser_count;
        m_entry->devToolsBrowser = nullptr;
        // Closes that follow the inspected view's own teardown arrive after
        // C# has disposed that view and its callback delegates.
        if (g_shutting_down || m_entry->closeInitiated) return;
        if (m_entry->callbacks.devToolsViewChanged)
            m_entry->callbacks.devToolsViewChanged(nullptr);
    }

    bool OnPreKeyEvent(CefRefPtr<CefBrowser> /*browser*/,
                       const CefKeyEvent& event,
                       CefEventHandle /*os_event*/,
                       bool* /*is_keyboard_shortcut*/) override
    {
        return forwardReservedKey(*m_entry, event);
    }

    bool OnKeyEvent(CefRefPtr<CefBrowser> /*browser*/,
                    const CefKeyEvent& event,
                    CefEventHandle /*os_event*/) override
    {
        return forwardUnhandledKey(*m_entry, event);
    }

private:
    std::shared_ptr<BrowserEntry> m_entry;

    IMPLEMENT_REFCOUNTING(OrionDevToolsClient);
};

// ---------------------------------------------------------------------------
// CEF initialization.
// ---------------------------------------------------------------------------

// Directory of this module (the engine DLL, not the exe) — CEF resources
// (icudtl.dat, *.pak, locales\) ship next to the engine DLL.
static std::wstring engineModuleDir()
{
    return moduleDirFromAddress(reinterpret_cast<const void*>(&engineModuleDir));
}

static void ensureCefInitialized(int64_t profileId)
{
    if (g_cef_initialized) return;

    orion::log_info("CEF: Initializing (external message pump)...");

    CefMainArgs main_args(GetModuleHandle(nullptr));

    const std::wstring exeDir = moduleDir(nullptr);

    CefSettings settings;
    settings.multi_threaded_message_loop = false;
    settings.external_message_pump = true;
    settings.no_sandbox = false;

#ifdef _DEBUG
    // Verbose logging to diagnose crashes. Log file goes next to the exe.
    settings.log_severity = LOGSEVERITY_VERBOSE;
    std::wstring logPath = exeDir + L"\\cef_debug.log";
    CefString(&settings.log_file) = logPath;
#else
    // Chromium's log names the pages that were open, private windows
    // included, so release builds don't write one.
    settings.log_severity = LOGSEVERITY_DISABLE;
#endif

    // Per-profile user data dir: root_cache_path and cache_path are equal, so
    // browsers use the default disk profile (<root>\Default) and need no
    // per-view request context. Per-profile because CEF holds a
    // process-singleton lock keyed on root_cache_path and Orion runs one
    // process per profile. profileId <= 0: shared root with no cache path —
    // fully in-memory browsing.
    if (profileId > 0) {
        std::wstring root = getProfileDataPath(profileId, EngineId::Blink).wstring();
        CefString(&settings.root_cache_path) = root;
        CefString(&settings.cache_path) = root;
        orion::log_info("CEF: user data dir=%ls", root.c_str());
    } else {
        CefString(&settings.root_cache_path) =
            orion::data_directory_path(kOrionAppId, {"blink"});
    }
    g_cef_profile_id = profileId;

    std::wstring engineDir = engineModuleDir();
    CefString(&settings.resources_dir_path) = engineDir;
    std::wstring localesDir = engineDir + L"\\locales";
    CefString(&settings.locales_dir_path) = localesDir;

    // Sec-CH-UA brand metadata is NOT derived from this string (it stays
    // Chromium-versioned); the per-view override and the request-handler
    // header strip keep client hints from contradicting the UA.
    if (!g_default_user_agent.empty())
        CefString(&settings.user_agent) = g_default_user_agent;

    if (!g_cef_app) g_cef_app = new OrionCefApp();
    g_cef_initialized = CefInitialize(main_args, settings, g_cef_app, nullptr);
    orion::log_info("CEF: CefInitialize %s", g_cef_initialized ? "succeeded" : "FAILED");

    // Kick-start the message pump — process any work queued during initialization.
    if (g_cef_initialized) {
        applyEnginePreferences();
        observeChromeExtensions();
        deleteOldCookies();
        CefDoMessageLoopWork();
    }
}

// ---------------------------------------------------------------------------
// Exported CEF pump API — called from C# via the watcher thread pattern.
// ---------------------------------------------------------------------------

HANDLE getCefWakeupEventHandle()
{
    if (!g_cef_wakeup_event)
        g_cef_wakeup_event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    return g_cef_wakeup_event;
}

void pumpCefMessageLoop()
{
    if (g_cef_initialized)
        CefDoMessageLoopWork();
}

// ---------------------------------------------------------------------------
// browser_engine.h implementation
// ---------------------------------------------------------------------------

static void applyPreferencesToContext(CefRefPtr<CefRequestContext> context, bool isPrivate);

static HWND createBrowserViewInternal(HWND parentHwnd, BrowserCallbacks callbacks, int64_t profileId, const char* initialUrl, bool isPrivate)
{
    const char* url = (initialUrl && *initialUrl) ? initialUrl : "about:blank";
    orion::log_info("CEF: createBrowserView%s — parent=%p profileId=%lld initialUrl='%s'",
        isPrivate ? " (private)" : "", parentHwnd, profileId, isPrivate ? "(private)" : url);

    ensureCefInitialized(profileId);
    if (!g_cef_initialized) {
        orion::log_error("CEF: createBrowserView — CefInitialize not done");
        return nullptr;
    }
    if (profileId != g_cef_profile_id) {
        orion::log_error("CEF: createBrowserView — profileId %lld, but this "
            "process's engine is bound to profile %lld (one profile per process)",
            profileId, g_cef_profile_id);
        return nullptr;
    }

    CefRefPtr<CefRequestContext> requestContext;
    if (isPrivate) {
        if (!g_private_context) {
            CefRequestContextSettings ctxSettings;
            // Empty cache_path creates an isolated in-memory incognito context.
            ctxSettings.persist_session_cookies = 0;
            g_private_context = CefRequestContext::CreateContext(ctxSettings, nullptr);
            if (!g_private_context) {
                orion::log_error("CEF: Failed to create private CefRequestContext");
                return nullptr;
            }
            applyPreferencesToContext(g_private_context, /*isPrivate=*/true);
            orion::log_info("CEF: Created in-memory private CefRequestContext");
        }
        requestContext = g_private_context;
    }

    auto entry = std::make_shared<BrowserEntry>();
    entry->callbacks = callbacks;
    entry->mainWindowHwnd = parentHwnd;
    entry->profileId = profileId;
    entry->isPrivate = isPrivate;

    CefWindowInfo windowInfo;
    windowInfo.SetAsChild(parentHwnd, CefRect(0, 0, 1, 1));
    windowInfo.runtime_style = browserRuntimeStyle();

    CefBrowserSettings browserSettings;
    CefRefPtr<OrionCefClient> client = new OrionCefClient(entry);

    auto browser = CefBrowserHost::CreateBrowserSync(
        windowInfo, client, url, browserSettings, nullptr, requestContext);

    if (!browser) {
        orion::log_error("CEF: CreateBrowserSync failed");
        return nullptr;
    }

    if (isPrivate)
        ++g_private_view_count;

    entry->browser = browser;

    HWND browserHwnd = browser->GetHost()->GetWindowHandle();
    g_browsers[browserHwnd] = entry;
    orion::log_info("CEF: createBrowserView%s — hwnd=%p, browser=%p, frame=%p",
        isPrivate ? " (private)" : "",
        browserHwnd, browser.get(),
        browser->GetMainFrame().get());

    return browserHwnd;
}

HWND createBrowserView(HWND parentHwnd, BrowserCallbacks callbacks, int64_t profileId, const char* initialUrl)
{
    return createBrowserViewInternal(parentHwnd, callbacks, profileId, initialUrl, false);
}

HWND createPrivateBrowserView(HWND parentHwnd, BrowserCallbacks callbacks, int64_t profileId, const char* initialUrl)
{
    return createBrowserViewInternal(parentHwnd, callbacks, profileId, initialUrl, true);
}

void forgetMainWindow(HWND mainWindowHwnd)
{
    if (!mainWindowHwnd)
        return;
    for (auto& [hwnd, entry] : g_browsers) {
        if (entry->popupParentHwnd && entry->mainWindowHwnd == mainWindowHwnd)
            entry->mainWindowHwnd = nullptr;
    }
    // Also popups still being created (dropping any CEF abandoned).
    std::erase_if(g_pending_popup_entries, [mainWindowHwnd](const std::weak_ptr<BrowserEntry>& p) {
        auto e = p.lock();
        if (!e)
            return true;
        if (e->mainWindowHwnd == mainWindowHwnd)
            e->mainWindowHwnd = nullptr;
        return false;
    });
}

void setPrivateSessionOpen(bool open)
{
    g_private_windows_open = open;
    releasePrivateContextIfDone();
}

void respondToMediaAccessPermission(int64_t requestId, bool allow)
{
    auto node = g_pendingMediaRequests.extract(requestId);
    if (node.empty()) return; // view already gone, or resolved by shutdown
    PendingMediaAccessRequest& pending = node.mapped();
    if (allow)
        pending.callback->Continue(pending.requestedPermissions);
    else
        pending.callback->Cancel();
}

void respondToAuthCredentials(int64_t requestId, bool allow,
                              const wchar_t* username, const wchar_t* password)
{
    auto node = g_pendingAuthRequests.extract(requestId);
    if (node.empty()) return; // view already gone, or cancelled by shutdown
    PendingAuthRequest& pending = node.mapped();
    if (allow)
        pending.callback->Continue(username ? username : L"", password ? password : L"");
    else
        pending.callback->Cancel();
}

void destroyBrowserView(HWND hwnd)
{
    auto it = g_browsers.find(hwnd);
    if (it != g_browsers.end()) {
        if (it->second->browser) {
            // Dropping a pending request's callback ref makes CEF deny it.
            int browserId = it->second->browser->GetIdentifier();
            std::erase_if(g_pendingMediaRequests,
                [browserId](const auto& entry) { return entry.second.browserId == browserId; });
            std::erase_if(g_pendingAuthRequests,
                [browserId](auto& entry) {
                    if (entry.second.browserId != browserId)
                        return false;
                    entry.second.callback->Cancel();
                    return true;
                });
            it->second->closeInitiated = true;
            // The DevTools browser must reach OnBeforeClose too before
            // CefShutdown; close it explicitly rather than relying on the
            // inspected contents' destruction to cascade.
            it->second->browser->GetHost()->CloseDevTools();
            it->second->browser->GetHost()->CloseBrowser(true);
            // DoClose returns true (client-managed window): we must destroy
            // the browser HWND ourselves or destruction never reaches
            // OnBeforeClose.
            destroyBrowserWindow(hwnd);
        }
        bool wasPrivate = it->second->isPrivate;
        g_browsers.erase(it);
        if (wasPrivate && g_private_view_count > 0) {
            --g_private_view_count;
            releasePrivateContextIfDone();
        }
    }
}

void cleanBrowserEngine()
{
    g_shutting_down = true;
    stopAdBlocker();

    // Denies (via the dropped callback refs) any media-access requests still
    // pending before the browsers close underneath them.
    g_pendingMediaRequests.clear();

    // Auth challenges want an explicit Cancel so their network requests fail
    // promptly rather than dangling into browser teardown.
    for (auto& [id, pending] : g_pendingAuthRequests)
        pending.callback->Cancel();
    g_pendingAuthRequests.clear();

    for (auto& [hwnd, entry] : g_browsers) {
        if (entry->browser) {
            entry->closeInitiated = true;
            entry->browser->GetHost()->CloseDevTools();
            entry->browser->GetHost()->CloseBrowser(true);
            // See destroyBrowserView: client-managed browser windows must be
            // destroyed by us for the close to reach OnBeforeClose.
            destroyBrowserWindow(hwnd);
        }
    }

    g_extensions_observer = nullptr;
    closeExtensionPopup();
    // Closing one removes it from the list.
    for (const auto& browser : std::vector(g_engine_browsers))
        browser->GetHost()->CloseBrowser(true);

    if (g_cef_initialized) {
        // Pump until every browser completes OnBeforeClose — including
        // closes initiated earlier via destroyBrowserView that were never
        // pumped to completion. CefShutdown requires all browsers to be
        // destroyed first. Keep g_browsers alive during this — CEF may
        // still access browser state during the close sequence.
        while (g_live_browser_count > 0)
            CefDoMessageLoopWork();

        g_browsers.clear();
        g_private_context = nullptr;
        g_private_view_count = 0;

        deleteCookiesOnQuit();

        // No CefDoMessageLoopWork after this point (pumpCefMessageLoop
        // self-gates on g_cef_initialized). CefShutdown drains remaining
        // tasks and tears down the Chrome profile, flushing cookies and
        // site data to disk.
        g_cef_initialized = false;
        orion::log_info("CEF: all browsers closed; calling CefShutdown");
        CefShutdown();
        orion::log_info("CEF: CefShutdown complete");
    } else {
        g_browsers.clear();
        g_private_context = nullptr;
        g_private_view_count = 0;
    }

    if (g_cef_wakeup_event) {
        CloseHandle(g_cef_wakeup_event);
        g_cef_wakeup_event = nullptr;
    }
}

HRESULT loadURL(HWND hwnd, const std::string& url)
{
    auto it = g_browsers.find(hwnd);
    orion::log_info("CEF: loadURL — hwnd=%p url='%s'", hwnd,
        it != g_browsers.end() ? logUrl(*it->second, url) : url.c_str());
    if (it == g_browsers.end()) {
        orion::log_error("CEF: loadURL — hwnd not in g_browsers (size=%zu)", g_browsers.size());
        return E_HANDLE;
    }
    if (!it->second->browser) {
        orion::log_error("CEF: loadURL — entry->browser is null");
        return E_HANDLE;
    }

    CefRefPtr<CefFrame> frame = it->second->browser->GetMainFrame();
    if (!frame) {
        orion::log_error("CEF: loadURL — GetMainFrame() returned null");
        return E_FAIL;
    }

    orion::log_info("CEF: loadURL — calling frame->LoadURL");
    frame->LoadURL(url);
    return S_OK;
}

void loadHTMLString(HWND hwnd, const std::string& html, const std::string& unreachableUrl)
{
    auto it = g_browsers.find(hwnd);
    if (it == g_browsers.end() || !it->second->browser) return;
    CefRefPtr<CefFrame> frame = it->second->browser->GetMainFrame();
    if (!frame) return;
    std::string dataUri = "data:text/html;base64," +
        CefURIEncode(CefBase64Encode(html.data(), html.size()), false).ToString();
    frame->LoadURL(dataUri);
}

void requestExitElementFullscreen(HWND hwnd)
{
    auto it = g_browsers.find(hwnd);
    if (it == g_browsers.end() || !it->second->browser) return;
    if (it->second->isElementFullscreen)
        it->second->browser->GetHost()->ExitFullscreen(/*will_cause_resize=*/true);
}

void reload(HWND hwnd)
{
    auto it = g_browsers.find(hwnd);
    if (it != g_browsers.end() && it->second->browser)
        it->second->browser->Reload();
}

void reloadBypassingCache(HWND hwnd)
{
    auto it = g_browsers.find(hwnd);
    if (it != g_browsers.end() && it->second->browser)
        it->second->browser->ReloadIgnoreCache();
}

void forward(HWND hwnd)
{
    auto it = g_browsers.find(hwnd);
    if (it != g_browsers.end() && it->second->browser)
        it->second->browser->GoForward();
}

void backward(HWND hwnd)
{
    auto it = g_browsers.find(hwnd);
    if (it != g_browsers.end() && it->second->browser)
        it->second->browser->GoBack();
}

static void setBoolPreference(CefRefPtr<CefRequestContext> context, const char* pref, bool on)
{
    CefRefPtr<CefValue> value = CefValue::Create();
    value->SetBool(on);
    CefString error;
    if (context && !context->SetPreference(pref, value, error))
        orion::log_error("CEF: SetPreference(%s) failed: %s", pref, error.ToString().c_str());
}

// Chrome's own settings write these profile preferences (the accessibility
// minimum font size, the JavaScript content default); CefBrowserSettings'
// equivalent fields are NOT honored under the Chrome bootstrap, while these
// apply immediately, open tabs included.
static void applyPreferencesToContext(CefRefPtr<CefRequestContext> context, bool isPrivate)
{
    if (!context)
        return;

    auto setPref = [&context](const char* pref, CefRefPtr<CefValue> value) {
        CefString error;
        if (!context->SetPreference(pref, value, error)) {
            orion::log_error("CEF: SetPreference(%s) failed: %s",
                pref, error.ToString().c_str());
        }
    };

    CefRefPtr<CefValue> fontSize = CefValue::Create();
    fontSize->SetInt(g_minimum_font_size);
    setPref("webkit.webprefs.minimum_font_size", fontSize);
    setPref("webkit.webprefs.minimum_logical_font_size", fontSize);

    CefRefPtr<CefValue> jsEnabled = CefValue::Create();
    jsEnabled->SetBool(g_javascript_enabled);
    setPref("webkit.webprefs.javascript_enabled", jsEnabled);

    // Chromium's CookieControlsMode: 0 allows third-party cookies, 1 blocks
    // them. Its own private-window default (2) doesn't recognize CEF's
    // in-memory contexts, so private windows ask for the block themselves.
    CefRefPtr<CefValue> cookieControls = CefValue::Create();
    cookieControls->SetInt(isPrivate || g_privacy.blockThirdPartyCookies ? 1 : 0);
    setPref("profile.cookie_controls_mode", cookieControls);

    CefRefPtr<CefValue> httpsUpgrades = CefValue::Create();
    httpsUpgrades->SetBool(g_privacy.httpsUpgrades != 0);
    setPref("https_upgrades.policy.upgrades_enabled", httpsUpgrades);

    // Chromium's HTTPS-First balanced mode is on by default and upgrades
    // pages whatever the preference above says, so it goes off with it.
    // A null value puts Chromium's own default back.
    CefRefPtr<CefValue> httpsFirst;
    if (g_privacy.httpsUpgrades == 0) {
        httpsFirst = CefValue::Create();
        httpsFirst->SetBool(false);
    }
    setPref("https_first_balanced_mode_enabled", httpsFirst);

    // Chromium keeps a history of its own (visited link colours use it).
    CefRefPtr<CefValue> historyDisabled = CefValue::Create();
    historyDisabled->SetBool(g_privacy.saveHistory == 0);
    setPref("history.saving_disabled", historyDisabled);

    // Empty URLs set the profile-default content setting. ALLOW stands
    // Chromium's own popup blocker down so every window.open reaches
    // OnBeforePopup and the app-side gesture gate decides.
    if (g_native_popup_blocking != -1) {
        context->SetContentSetting(CefString(), CefString(),
            CEF_CONTENT_SETTING_TYPE_POPUPS,
            g_native_popup_blocking == 0 ? CEF_CONTENT_SETTING_VALUE_ALLOW
                                         : CEF_CONTENT_SETTING_VALUE_DEFAULT);
    }
}

static void applyEnginePreferences()
{
    if (!g_cef_initialized)
        return;  // applied after CefInitialize instead
    CefRefPtr<CefRequestContext> globalContext = CefRequestContext::GetGlobalContext();
    applyPreferencesToContext(globalContext, /*isPrivate=*/false);
    if (g_private_context)
        applyPreferencesToContext(g_private_context, /*isPrivate=*/true);

    // Programs such as Acrobat and Google Drive register extensions for Chrome
    // in the Windows registry, and Chromium would pick them up too. It reads
    // this preference while loading the profile, so it counts from the next
    // launch on; that is why it is set with the extensions setting off as well.
    setBoolPreference(globalContext, "extensions.block_external_extensions", true);
    // Orion shows downloads itself; this is Chromium's own bubble for them.
    setBoolPreference(globalContext, "download_bubble.partial_view_enabled", false);

    orion::log_info(
        "CEF: engine preferences applied — minimum font size %d, javascript %d, native popup blocking %d",
        g_minimum_font_size, g_javascript_enabled ? 1 : 0, g_native_popup_blocking);
}

void setMinimumFontSize(int32_t size)
{
    g_minimum_font_size = size > 0 ? size : 0;
    applyEnginePreferences();
}

void setJavaScriptEnabled(bool enabled)
{
    g_javascript_enabled = enabled;
    applyEnginePreferences();
}

void setNativePopupBlocking(bool enabled)
{
    g_native_popup_blocking = enabled ? 1 : 0;
    applyEnginePreferences();
}

// Deletes the cookies older than the age limit, counted from their creation.
class OldCookieVisitor : public CefCookieVisitor
{
public:
    explicit OldCookieVisitor(int64_t maxAgeSeconds)
        : m_cutoff(CefBaseTime::Now().val - maxAgeSeconds * 1000000) {}

    bool Visit(const CefCookie& cookie, int, int, bool& deleteCookie) override
    {
        deleteCookie = cookie.creation.val < m_cutoff;
        return true;
    }

private:
    const int64_t m_cutoff;  // microseconds, like cef_basetime_t
    IMPLEMENT_REFCOUNTING(OldCookieVisitor);
};

static void deleteOldCookies()
{
    if (!g_cef_initialized || g_privacy.cookieMaxAgeSeconds <= 0)
        return;
    if (CefRefPtr<CefCookieManager> manager = CefCookieManager::GetGlobalManager(nullptr))
        manager->VisitAllCookies(new OldCookieVisitor(g_privacy.cookieMaxAgeSeconds));
}

class CookiesDeletedCallback : public CefDeleteCookiesCallback
{
public:
    explicit CookiesDeletedCallback(std::shared_ptr<bool> done) : m_done(std::move(done)) {}
    void OnComplete(int num_deleted) override
    {
        orion::log_info("CEF: deleted %d cookies on quit", num_deleted);
        *m_done = true;
    }

private:
    std::shared_ptr<bool> m_done;
    IMPLEMENT_REFCOUNTING(CookiesDeletedCallback);
};

// "Automatically delete cookies: On quit". Runs once every page is closed, so
// none can set a new one. The next launch deletes the cookie files as well
// (SiteDataCleanup.cs), which covers a crash and a timeout here.
static void deleteCookiesOnQuit()
{
    if (g_privacy.cookieMaxAgeSeconds != PrivacyOptions::CookiesUntilQuit)
        return;
    CefRefPtr<CefCookieManager> manager = CefCookieManager::GetGlobalManager(nullptr);
    auto done = std::make_shared<bool>(false);
    if (!manager || !manager->DeleteCookies(CefString(), CefString(), new CookiesDeletedCallback(done)))
        return;
    const ULONGLONG deadline = GetTickCount64() + 3000;
    while (!*done && GetTickCount64() < deadline) {
        CefDoMessageLoopWork();
        Sleep(1);
    }
    if (!*done)
        orion::log_warning("CEF: deleting cookies on quit timed out");
}

void setPrivacyOptions(const PrivacyOptions& options)
{
    g_privacy = options;
    g_remove_trackers_mode = options.removeTrackersMode;
    applyEnginePreferences();
    deleteOldCookies();
}

void setCustomUserAgent(HWND hwnd, const wchar_t* userAgent)
{
    auto it = g_browsers.find(hwnd);
    if (it == g_browsers.end()) return;
    std::string value = userAgent ? narrow(userAgent) : "";
    // Null asks for Chromium's own. If this launch started with another
    // default (see g_default_user_agent), spell it out until the next one.
    if (!userAgent && !g_default_user_agent.empty()) {
        value = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/"
            + std::to_string(cef_version_info(4)) + ".0.0.0 Safari/537.36";
    }
    if (it->second->customUserAgent == value) return;
    it->second->customUserAgent = value;
    applyUserAgentOverride(*it->second);
}

void setDefaultUserAgent(const wchar_t* userAgent)
{
    g_default_user_agent = userAgent ? userAgent : L"";
    if (g_cef_initialized)
        orion::log_warning("CEF: setDefaultUserAgent after CefInitialize — "
                           "takes effect on next launch");
}

bool startDownload(const char* url)
{
    // A restart belongs to the profile's regular session: never issue it
    // through a private browser (wrong cookies, and the response would be
    // tied to the regular download record).
    for (auto& [hwnd, entry] : g_browsers) {
        if (entry->browser && !entry->isPrivate) {
            entry->browser->GetHost()->StartDownload(url);
            return true;
        }
    }
    orion::log_warning("CEF: startDownload — no regular browser to download through");
    return false;
}

void setUseDarkAppearance(bool useDarkAppearance)
{
    g_useDarkAppearance = useDarkAppearance;
    for (auto& [hwnd, entry] : g_browsers) {
        if (entry->browser)
            applyColorSchemeOverride(entry->browser);
        if (entry->devToolsBrowser)
            applyColorSchemeOverride(entry->devToolsBrowser);
    }
}

void executeJavaScript(HWND hwnd, const char* script)
{
    auto it = g_browsers.find(hwnd);
    if (it == g_browsers.end() || !it->second->browser) return;
    auto frame = it->second->browser->GetMainFrame();
    if (frame)
        frame->ExecuteJavaScript(script, frame->GetURL(), 0);
}

void findInPage(HWND hwnd, const char* text, bool forward, bool findNext)
{
    auto it = g_browsers.find(hwnd);
    if (it == g_browsers.end() || !it->second->browser) return;
    it->second->browser->GetHost()->Find(text, forward, /*matchCase=*/false, findNext);
}

void requestTabSnapshot(HWND hwnd, int32_t maxPixelWidth)
{
    auto it = g_browsers.find(hwnd);
    if (it == g_browsers.end())
        return;
    requestSnapshot(*it->second, maxPixelWidth);
}

void stopFindInPage(HWND hwnd, bool clearSelection)
{
    auto it = g_browsers.find(hwnd);
    if (it == g_browsers.end() || !it->second->browser) return;
    it->second->browser->GetHost()->StopFinding(clearSelection);
}

// Chromium's zoom level is logarithmic: factor = 1.2 ^ level.
void setPageZoom(HWND hwnd, int32_t percent)
{
    auto it = g_browsers.find(hwnd);
    if (it == g_browsers.end() || !it->second->browser || percent <= 0) return;
    double level = std::log(percent / 100.0) / std::log(1.2);
    it->second->browser->GetHost()->SetZoomLevel(level);
}

int32_t getPageZoom(HWND hwnd)
{
    auto it = g_browsers.find(hwnd);
    if (it == g_browsers.end() || !it->second->browser) return 100;
    double level = it->second->browser->GetHost()->GetZoomLevel();
    return static_cast<int32_t>(std::lround(std::pow(1.2, level) * 100.0));
}

void printPage(HWND hwnd)
{
    auto it = g_browsers.find(hwnd);
    if (it == g_browsers.end() || !it->second->browser) return;
    it->second->browser->GetHost()->Print();
}

void executeContextMenuCommand(HWND hwnd, WebContextMenuCommand command, const char* arg, int32_t x, int32_t y)
{
    auto it = g_browsers.find(hwnd);
    if (it == g_browsers.end() || !it->second->browser) return;
    auto browser = it->second->browser;

    // Edit commands target the focused frame (the field the menu was for);
    // renderer focus survives the app menu taking Win32 focus.
    CefRefPtr<CefFrame> frame = browser->GetFocusedFrame();
    if (!frame) frame = browser->GetMainFrame();

    switch (command) {
    case WebContextMenuCommandBack:      browser->GoBack(); break;
    case WebContextMenuCommandForward:   browser->GoForward(); break;
    case WebContextMenuCommandReload:    browser->Reload(); break;
    case WebContextMenuCommandUndo:      if (frame) frame->Undo(); break;
    case WebContextMenuCommandRedo:      if (frame) frame->Redo(); break;
    case WebContextMenuCommandCut:       if (frame) frame->Cut(); break;
    case WebContextMenuCommandCopy:      if (frame) frame->Copy(); break;
    case WebContextMenuCommandPaste:     if (frame) frame->Paste(); break;
    case WebContextMenuCommandDelete:    if (frame) frame->Delete(); break;
    case WebContextMenuCommandSelectAll: if (frame) frame->SelectAll(); break;
    case WebContextMenuCommandPrint:     browser->GetHost()->Print(); break;
    case WebContextMenuCommandSaveUrl:
        if (arg && *arg)
            browser->GetHost()->StartDownload(arg);
        break;
    case WebContextMenuCommandInspectElement:
        // x/y are the request's coordinates — same unit space GetXCoord
        // produced, so they pass through unconverted.
        showDevTools(hwnd, x, y);
        break;
    }
}

void showDevTools(HWND hwnd, int32_t x, int32_t y)
{
    auto it = g_browsers.find(hwnd);
    if (it == g_browsers.end() || !it->second->browser) return;
    BrowserEntry& entry = *it->second;

    // Chrome style with a native parent is the only DevTools form CEF offers
    // outside Views hosting: a frameless child of the window that hosts the
    // inspected view, positioned by C# once OnAfterCreated reports it. The
    // window info is ignored when DevTools is already open — then this only
    // focuses it (and inspects the element).
    CefWindowInfo windowInfo;
    HWND parent = entry.popupParentHwnd ? entry.popupParentHwnd : entry.mainWindowHwnd;
    windowInfo.SetAsChild(parent, CefRect(0, 0, 1, 1));
    CefPoint inspectAt = x >= 0 && y >= 0 ? CefPoint(x, y) : CefPoint();
    entry.browser->GetHost()->ShowDevTools(windowInfo, new OrionDevToolsClient(it->second),
        CefBrowserSettings(), inspectAt);
}

void closeDevTools(HWND hwnd)
{
    auto it = g_browsers.find(hwnd);
    if (it == g_browsers.end() || !it->second->browser) return;
    it->second->browser->GetHost()->CloseDevTools();
}
