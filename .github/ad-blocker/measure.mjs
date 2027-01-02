// Loads pages in a running browser over DevTools and prints one line per page:
// load time, requests, data, what was blocked. node measure.mjs <label> <url>...
import { writeFileSync } from 'node:fs';
const [label, ...sites] = process.argv.slice(2);
const sleep = ms => new Promise(r => setTimeout(r, ms));

let page;
for (let i = 0; i < 40 && !page; i++) {
  const tabs = await fetch('http://127.0.0.1:9222/json/list').then(r => r.json()).catch(() => []);
  page = tabs.find(t => t.type === 'page' && !t.url.startsWith('devtools'));
  if (!page) await sleep(1000);
}
if (!page) { console.log('NOPAGE'); process.exit(1); }

const ws = new WebSocket(page.webSocketDebuggerUrl);
await new Promise((ok, no) => { ws.onopen = ok; ws.onerror = no; });
let next = 1; const waiting = new Map(); let onEvent = () => {};
const send = (method, params = {}, sessionId) => new Promise(ok => {
  const id = next++; waiting.set(id, ok); ws.send(JSON.stringify({ id, method, params, sessionId }));
  setTimeout(() => ok({}), 15000).unref?.();
});
ws.onmessage = e => {
  const m = JSON.parse(e.data);
  if (m.id) { waiting.get(m.id)?.(m.result ?? {}); waiting.delete(m.id); return; }
  onEvent(m);
};
const attach = { autoAttach: true, waitForDebuggerOnStart: true, flatten: true };

for (const site of sites) {
  const urls = new Map(), failed = new Map(); let bytes = 0, loaded; const start = Date.now();
  onEvent = m => {
    const p = m.params, key = m.sessionId + ' ' + p?.requestId;
    if (m.method === 'Target.attachedToTarget') {
      send('Network.enable', {}, p.sessionId); send('Target.setAutoAttach', attach, p.sessionId);
      send('Runtime.runIfWaitingForDebugger', {}, p.sessionId);
    } else if (m.method === 'Network.requestWillBeSent') { if (/^http/.test(p.request.url)) urls.set(key, p.request.url); }
    else if (m.method === 'Network.loadingFinished') bytes += p.encodedDataLength;
    else if (m.method === 'Network.loadingFailed') failed.set(key, p.blockedReason || p.errorText);
    else if (m.method === 'Page.loadEventFired' && !m.sessionId) loaded ??= Date.now() - start;
  };
  await send('Page.enable'); await send('Network.enable'); await send('Target.setAutoAttach', attach);
  await send('Network.clearBrowserCache');
  const began = Date.now();
  await send('Page.navigate', { url: site });
  while (!loaded && Date.now() - began < 20000) await sleep(100);
  await sleep(3000);
  const title = (await send('Runtime.evaluate', { expression: 'document.title + " | " + document.body.innerText.length' })).result?.value;
  const reasons = {};
  for (const [key, why] of failed) if (urls.has(key)) reasons[why] = (reasons[why] ?? 0) + 1;
  const hosts = {};
  for (const url of urls.values()) { const h = new URL(url).host; hosts[h] = (hosts[h] ?? 0) + 1; }
  console.log(`LOAD ${label} ${site} load=${loaded ?? 'none'} requests=${urls.size} hosts=${Object.keys(hosts).length} kB=${Math.round(bytes / 1024)} failed=${JSON.stringify(reasons)} title="${title}"`);
  console.log(`HOSTS ${label} ${site} ${Object.keys(hosts).join(' ')}`);
  const shot = (await send('Page.captureScreenshot', { format: 'jpeg', quality: 45 })).data;
  if (shot && /1$/.test(label)) {
    const name = label + '-' + new URL(site).host;
    for (let i = 0; i < shot.length; i += 4000) console.log(`SHOT ${name} ${shot.slice(i, i + 4000)}`);
  }
}
process.exit(0);
