//! Times list loading and request checks:
//! cargo run --release --example measure -- easylist.txt easyprivacy.txt
use std::{env, fs, hint::black_box, time::Instant};

use adblock::{Engine, lists::{FilterSet, ParseOptions, RuleTypes}, request::Request};

fn main() {
    let texts: Vec<String> = env::args().skip(1).map(|p| fs::read_to_string(p).unwrap()).collect();
    let start = Instant::now();
    let mut filters = FilterSet::new(false);
    for text in texts {
        filters.add_filter_list(text, ParseOptions { rule_types: RuleTypes::NetworkOnly, ..Default::default() });
    }
    let engine = Engine::new_with_filter_set(filters);
    println!("lists ready in {:?}, {} KB of rules", start.elapsed(), engine.serialize().len() / 1024);

    let page = "https://www.example.com/news/today";
    let requests = [
        ("https://www.example.com/static/app.3f2a.js", "script"),
        ("https://cdn.example.net/images/photo-1024x768.jpg?w=800", "image"),
        ("https://fonts.gstatic.com/s/inter/v13/a.woff2", "font"),
        ("https://www.google-analytics.com/analytics.js", "script"),
        ("https://securepubads.g.doubleclick.net/tag/js/gpt.js", "script"),
        ("https://connect.facebook.net/en_US/fbevents.js", "script"),
        ("https://api.example.com/v1/articles?page=2&limit=20", "xhr"),
        ("https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js", "script"),
    ];
    for (url, kind) in requests {
        let request = Request::new(url, page, kind, "GET").unwrap();
        println!("{} {url}", if engine.check_network_request(&request).should_block() { "blocked" } else { "allowed" });
    }
    const ROUNDS: usize = 20_000;
    let start = Instant::now();
    for _ in 0..ROUNDS {
        for (url, kind) in requests {
            let request = Request::new(black_box(url), page, kind, "GET").unwrap();
            black_box(engine.check_network_request(&request).should_block());
        }
    }
    println!("{:?} per request", start.elapsed() / (ROUNDS * requests.len()) as u32);
}
