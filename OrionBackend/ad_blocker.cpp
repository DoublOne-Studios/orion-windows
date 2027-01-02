#include "pch.h"
#include "ad_blocker.h"
#include "common/src/log.h"

#include <atomic>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <memory>
#include <thread>

namespace {

struct RustEngine;

// The functions in OrionAdblock/src/lib.rs.
struct Library
{
    uint32_t (*abiVersion)() = nullptr;
    RustEngine* (*create)(const uint8_t* const* lists, const size_t* lengths, size_t count) = nullptr;
    bool (*shouldBlock)(const RustEngine*, const char* url, const char* source,
                        const char* type, const char* method) = nullptr;
    void (*destroy)(RustEngine*) = nullptr;
};

constexpr uint32_t kAbiVersion = 1;

template <typename Function>
bool resolve(HMODULE module, const char* name, Function& function)
{
    function = reinterpret_cast<Function>(GetProcAddress(module, name));
    return function != nullptr;
}

// Null when the DLL is missing or doesn't match. Never unloaded.
const Library* library()
{
    static const Library* loaded = []() -> const Library* {
        const std::filesystem::path path =
            std::filesystem::path(moduleDirFromAddress(&kAbiVersion)) / L"orion_adblock.dll";
        HMODULE module = LoadLibraryExW(path.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
        if (!module) {
            orion::log_warning("Ad blocker: orion_adblock.dll not loaded (error %lu)", GetLastError());
            return nullptr;
        }
        static Library functions;
        if (!resolve(module, "orion_adblock_abi_version", functions.abiVersion)
            || functions.abiVersion() != kAbiVersion
            || !resolve(module, "orion_adblock_create", functions.create)
            || !resolve(module, "orion_adblock_should_block", functions.shouldBlock)
            || !resolve(module, "orion_adblock_destroy", functions.destroy)) {
            orion::log_error("Ad blocker: orion_adblock.dll doesn't match this build");
            return nullptr;
        }
        return &functions;
    }();
    return loaded;
}

// Requests on CEF's IO thread share the engine; it goes once the last one is
// done with it. Both are leaked on purpose, so neither runs a destructor while
// the process exits.
std::atomic<std::shared_ptr<const RustEngine>>& currentEngine()
{
    static auto& engine = *new std::atomic<std::shared_ptr<const RustEngine>>;
    return engine;
}

std::thread& loaderThread()
{
    static auto& thread = *new std::thread;
    return thread;
}

std::atomic<bool> g_on{false};

void waitForLoader()
{
    if (loaderThread().joinable())
        loaderThread().join();
}

std::string readFile(const std::filesystem::path& path)
{
    std::ifstream file(path, std::ios::binary);
    return std::string(std::istreambuf_iterator<char>(file), {});
}

void loadLists(const Library& lib, const std::filesystem::path& folder)
{
    const ULONGLONG start = GetTickCount64();
    std::vector<std::string> texts;
    std::error_code error;
    for (const auto& entry : std::filesystem::directory_iterator(folder, error)) {
        if (entry.path().extension() == L".txt")
            texts.push_back(readFile(entry.path()));
    }
    std::vector<const uint8_t*> lists;
    std::vector<size_t> lengths;
    for (const std::string& text : texts) {
        lists.push_back(reinterpret_cast<const uint8_t*>(text.data()));
        lengths.push_back(text.size());
    }

    RustEngine* engine = lib.create(lists.data(), lengths.data(), lists.size());
    if (!engine) {
        orion::log_warning("Ad blocker: no usable filter list");
        return;
    }
    currentEngine() = std::shared_ptr<const RustEngine>(
        engine, [destroy = lib.destroy](const RustEngine* old) { destroy(const_cast<RustEngine*>(old)); });
    g_on = true;
    orion::log_info("Ad blocker: on, %zu lists ready in %llu ms", lists.size(), GetTickCount64() - start);
}

} // namespace

bool setAdBlockLists(const wchar_t* folder)
{
    if (!folder || !*folder) {
        stopAdBlocker();
        return true;
    }
    const Library* lib = library();
    if (!lib)
        return false;
    waitForLoader();
    loaderThread() = std::thread([lib, path = std::filesystem::path(folder)] {
        // Out of memory or an unreadable folder: pages load unblocked.
        try {
            loadLists(*lib, path);
        } catch (const std::exception& e) {
            orion::log_error("Ad blocker: loading the lists failed: %s", e.what());
        }
    });
    return true;
}

void stopAdBlocker()
{
    waitForLoader();
    g_on = false;
    currentEngine() = nullptr;
}

bool adBlockerIsOn()
{
    return g_on;
}

bool adBlockerBlocks(const std::string& url, const std::string& source,
                     const char* type, const std::string& method)
{
    const std::shared_ptr<const RustEngine> engine = currentEngine().load();
    return engine && library()->shouldBlock(engine.get(), url.c_str(), source.c_str(), type, method.c_str());
}
