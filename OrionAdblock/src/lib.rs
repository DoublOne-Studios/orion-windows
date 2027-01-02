//! C interface to adblock-rust, loaded by the Blink engine plugin
//! (OrionBackend/ad_blocker.cpp, which declares the same functions).

use std::ffi::{CStr, c_char};
use std::panic::{AssertUnwindSafe, catch_unwind};

use adblock::lists::{FilterSet, ParseOptions, RuleTypes};
use adblock::request::Request;
use adblock::Engine;

/// Bump when a signature below changes; ad_blocker.cpp refuses another value.
const ABI_VERSION: u32 = 1;

#[unsafe(no_mangle)]
pub extern "C" fn orion_adblock_abi_version() -> u32 {
    ABI_VERSION
}

/// Builds an engine from `count` filter lists. Returns null if there is no
/// usable list. Free the result with `orion_adblock_destroy`.
///
/// # Safety
/// `lists` must point to `count` pointers and `lengths` to `count` lengths,
/// each pair describing readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn orion_adblock_create(
    lists: *const *const u8,
    lengths: *const usize,
    count: usize,
) -> *mut Engine {
    if lists.is_null() || lengths.is_null() || count == 0 {
        return std::ptr::null_mut();
    }
    let texts: Vec<String> = (0..count)
        .filter_map(|i| {
            let (data, length) = unsafe { (*lists.add(i), *lengths.add(i)) };
            if data.is_null() || length == 0 {
                return None;
            }
            let bytes = unsafe { std::slice::from_raw_parts(data, length) };
            Some(String::from_utf8_lossy(bytes).into_owned())
        })
        .collect();
    catch_unwind(|| build_engine(texts))
        .ok()
        .flatten()
        .map_or(std::ptr::null_mut(), |engine| Box::into_raw(Box::new(engine)))
}

fn build_engine(texts: Vec<String>) -> Option<Engine> {
    if texts.is_empty() {
        return None;
    }
    // Requests only: the rules that hide elements in a page aren't used yet.
    let options = ParseOptions {
        rule_types: RuleTypes::NetworkOnly,
        ..ParseOptions::default()
    };
    let mut filters = FilterSet::new(false);
    for text in texts {
        filters.add_filter_list(text, options);
    }
    Some(Engine::new_with_filter_set(filters))
}

/// Whether the lists say to block a request. `source_url` is the page (or its
/// origin) that asks for `url`, and may be empty. Any thread.
///
/// # Safety
/// `engine` must come from `orion_adblock_create`; the strings must be
/// null-terminated.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn orion_adblock_should_block(
    engine: *const Engine,
    url: *const c_char,
    source_url: *const c_char,
    request_type: *const c_char,
    method: *const c_char,
) -> bool {
    let Some(engine) = (unsafe { engine.as_ref() }) else {
        return false;
    };
    let (Some(url), Some(source_url), Some(request_type), Some(method)) = (unsafe {
        (text(&url), text(&source_url), text(&request_type), text(&method))
    }) else {
        return false;
    };
    // A page must never break because a rule couldn't be checked.
    catch_unwind(AssertUnwindSafe(|| {
        Request::new(url, source_url, request_type, method)
            .is_ok_and(|request| engine.check_network_request(&request).should_block())
    }))
    .unwrap_or(false)
}

unsafe fn text(value: &*const c_char) -> Option<&str> {
    if value.is_null() {
        return None;
    }
    unsafe { CStr::from_ptr(*value) }.to_str().ok()
}

/// # Safety
/// `engine` must come from `orion_adblock_create` and not be used afterwards.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn orion_adblock_destroy(engine: *mut Engine) {
    if !engine.is_null() {
        drop(unsafe { Box::from_raw(engine) });
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::CString;

    const LIST: &str = "[Adblock Plus 2.0]\n\
        ! Title: Test\n\
        ||ads.example^\n\
        ||tracker.example^$third-party\n\
        /banner/*$image\n\
        @@||ads.example/allowed.js$script\n\
        ||own.example^$domain=news.example\n\
        ##.ad-box\n";

    fn create(lists: &[&[u8]]) -> *mut Engine {
        let pointers: Vec<_> = lists.iter().map(|list| list.as_ptr()).collect();
        let lengths: Vec<_> = lists.iter().map(|list| list.len()).collect();
        unsafe { orion_adblock_create(pointers.as_ptr(), lengths.as_ptr(), lists.len()) }
    }

    fn blocks(engine: *const Engine, url: &str, source: &str, kind: &str) -> bool {
        let [url, source, kind, method] =
            [url, source, kind, "GET"].map(|value| CString::new(value).unwrap());
        unsafe {
            orion_adblock_should_block(
                engine, url.as_ptr(), source.as_ptr(), kind.as_ptr(), method.as_ptr())
        }
    }

    #[test]
    fn blocks_what_the_list_names() {
        let engine = create(&[LIST.as_bytes()]);
        let page = "https://news.example/";
        assert!(blocks(engine, "https://ads.example/a.js", page, "script"));
        assert!(blocks(engine, "https://cdn.ads.example/a.js", page, "script"));
        assert!(blocks(engine, "https://news.example/banner/1.png", page, "image"));
        assert!(!blocks(engine, "https://news.example/banner/1.js", page, "script"));
        assert!(!blocks(engine, "https://news.example/story.html", page, "xhr"));
        unsafe { orion_adblock_destroy(engine) };
    }

    #[test]
    fn respects_exceptions_and_first_parties() {
        let engine = create(&[LIST.as_bytes()]);
        assert!(!blocks(engine, "https://ads.example/allowed.js", "https://news.example", "script"));
        assert!(blocks(engine, "https://tracker.example/t.gif", "https://news.example", "image"));
        assert!(!blocks(engine, "https://tracker.example/t.gif", "https://www.tracker.example", "image"));
        assert!(blocks(engine, "https://own.example/x", "https://news.example", "xhr"));
        assert!(!blocks(engine, "https://own.example/x", "https://other.example", "xhr"));
        unsafe { orion_adblock_destroy(engine) };
    }

    #[test]
    fn combines_lists_and_skips_empty_ones() {
        let engine = create(&[b"||one.example^\n", b"", b"||two.example^\n"]);
        assert!(blocks(engine, "https://one.example/", "", "script"));
        assert!(blocks(engine, "https://two.example/", "", "script"));
        unsafe { orion_adblock_destroy(engine) };
        assert!(create(&[b""]).is_null());
        assert!(create(&[]).is_null());
    }

    #[test]
    fn bad_input_blocks_nothing() {
        let engine = create(&[LIST.as_bytes(), b"\xff\xfe||broken^\n"]);
        assert!(!blocks(engine, "", "", "script"));
        assert!(!blocks(engine, "not a url", "https://news.example", "script"));
        assert!(!blocks(engine, "https://ads.example/a.js", "null", "script"));
        assert!(!blocks(std::ptr::null(), "https://ads.example/a.js", "", "script"));
        let url = CString::new("https://ads.example/").unwrap();
        assert!(!unsafe {
            orion_adblock_should_block(
                engine, url.as_ptr(), std::ptr::null(), url.as_ptr(), url.as_ptr())
        });
        unsafe { orion_adblock_destroy(engine) };
        unsafe { orion_adblock_destroy(std::ptr::null_mut()) };
    }

    #[test]
    fn can_be_checked_from_several_threads() {
        fn assert_shareable<T: Send + Sync>() {}
        assert_shareable::<Engine>();
    }
}
