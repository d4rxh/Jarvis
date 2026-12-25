// Keeps the page itself available without a network. Data lives in the page's own storage, never in this cache.
const V = "itachi-1", FILES = ["./", "app.css", "app.js", "box.js", "anek.ttf", "icon.svg", "manifest.webmanifest"];
addEventListener("install", e => e.waitUntil(caches.open(V).then(c => c.addAll(FILES)).then(() => skipWaiting())));
addEventListener("activate", e => e.waitUntil(caches.keys().then(k => Promise.all(k.filter(x => x !== V).map(x => caches.delete(x)))).then(() => clients.claim())));
addEventListener("fetch", e => { const u = new URL(e.request.url); if (e.request.method !== "GET" || u.pathname.startsWith("/v1/")) return; e.respondWith(fetch(e.request).then(r => { if (r.ok) { const c = r.clone(); caches.open(V).then(x => x.put(e.request, c)); } return r; }).catch(() => caches.match(e.request, { ignoreSearch: true }))); });
