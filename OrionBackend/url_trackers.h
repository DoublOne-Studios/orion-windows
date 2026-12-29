#pragma once

#include <algorithm>
#include <array>
#include <string>
#include <string_view>

// Removes tracking parameters from a URL's query (Settings > Privacy >
// "Remove trackers from URLs"). Everything else in the URL stays byte for
// byte. The names follow Firefox's query-stripping list, which orion-linux
// uses too, plus the utm_ campaign tags.

inline bool isTrackingParameter(std::string_view name)
{
    static constexpr std::array<std::string_view, 21> names = {
        "__hsfp", "__hssc", "__hstc", "__s", "_hsenc", "_openstat", "dclid",
        "fbclid", "gbraid", "gclid", "hsctatracking", "mc_eid", "mkt_tok",
        "msclkid", "oly_anon_id", "twclid", "vero_id", "wbraid", "wickedid",
        "yclid", "ysclid",
    };
    std::string lower(name);
    std::transform(lower.begin(), lower.end(), lower.begin(),
        [](unsigned char c) { return static_cast<char>(c >= 'A' && c <= 'Z' ? c - 'A' + 'a' : c); });
    return lower.starts_with("utm_")
        || std::find(names.begin(), names.end(), lower) != names.end();
}

// An ad click on this host is only a redirect that reads its own parameters,
// so stripping them would break the link.
inline bool keepsTrackingParameters(std::string_view url)
{
    const size_t scheme = url.find("://");
    if (scheme == std::string_view::npos)
        return true;
    std::string_view host = url.substr(scheme + 3);
    host = host.substr(0, host.find_first_of("/?#"));
    if (const size_t at = host.rfind('@'); at != std::string_view::npos)
        host.remove_prefix(at + 1);
    host = host.substr(0, host.find(':'));
    constexpr std::string_view adHost = "googleadservices.com";
    return host.ends_with(adHost)
        && (host.size() == adHost.size() || host[host.size() - adHost.size() - 1] == '.');
}

inline std::string removeTrackingParameters(const std::string& url)
{
    if (!url.starts_with("http://") && !url.starts_with("https://"))
        return url;
    const size_t fragment = std::min(url.find('#'), url.size());
    const size_t question = url.find('?');
    if (question >= fragment || keepsTrackingParameters(url))
        return url;

    std::string kept;
    bool removed = false;
    bool first = true;
    const std::string_view query = std::string_view(url).substr(question + 1, fragment - question - 1);
    for (size_t start = 0; start <= query.size();) {
        const size_t end = std::min(query.find('&', start), query.size());
        const std::string_view parameter = query.substr(start, end - start);
        if (isTrackingParameter(parameter.substr(0, parameter.find('=')))) {
            removed = true;
        } else {
            if (!first)
                kept += '&';
            kept += parameter;
            first = false;
        }
        start = end + 1;
    }
    if (!removed)
        return url;

    std::string result = url.substr(0, question);
    if (!kept.empty())
        result += '?' + kept;
    return result + url.substr(fragment);
}
