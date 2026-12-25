// JARVIS's cloud node: a mailbox between the PC and the phone.
// Everything it stores is encrypted before it arrives. It has no key, so it cannot read, search or act on any of it.
const LIMIT = 256 * 1024, WAITING = 200;
const json = (o, status = 200) => new Response(JSON.stringify(o), { status, headers: { "content-type": "application/json", "cache-control": "no-store" } });
const hex = b => [...new Uint8Array(b)].map(x => x.toString(16).padStart(2, "0")).join("");
const same = (a, b) => { if (!a || !b || a.length !== b.length) return false; let d = 0; for (let i = 0; i < a.length; i++) d |= a.charCodeAt(i) ^ b.charCodeAt(i); return d === 0; };

/** Only fingerprints of the two access tokens are stored here, so a leak of the settings doesn't let anyone in. */
async function who(request, env) {
  const t = (request.headers.get("authorization") || "").replace(/^Bearer /, ""); if (t.length < 32) return null;
  const h = hex(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(t)));
  return same(h, env.PC_HASH) ? "pc" : same(h, env.PHONE_HASH) ? "phone" : null;
}
async function body(request) {
  if (Number(request.headers.get("content-length") || 0) > LIMIT) return null;
  const s = await request.text(); if (s.length > LIMIT) return null;
  try { const o = JSON.parse(s); return typeof o.box === "string" && /^[A-Za-z0-9_-]+$/.test(o.box) ? o : null; } catch { return null; }
}

async function api(request, env, path) {
  const me = await who(request, env); if (!me) return json({ error: "Not allowed." }, 401);
  const m = request.method, db = env.DB;
  if (path === "/v1/snapshot" && m === "GET") {
    const r = await db.prepare("SELECT seq, box, at FROM snapshot WHERE id=1").first(); return r ? json(r) : json({ error: "Nothing yet." }, 404);
  }
  if (path === "/v1/snapshot" && m === "PUT") {
    if (me !== "pc") return json({ error: "Not allowed." }, 403); const b = await body(request); if (!b || !Number.isSafeInteger(b.seq)) return json({ error: "Bad request." }, 400);
    // An older snapshot can never replace a newer one, whatever order the requests arrive in.
    const r = await db.prepare("INSERT INTO snapshot(id,seq,box,at) VALUES(1,?,?,?) ON CONFLICT(id) DO UPDATE SET seq=excluded.seq, box=excluded.box, at=excluded.at WHERE excluded.seq>snapshot.seq").bind(b.seq, b.box, Date.now()).run();
    return r.meta.changes ? json({ ok: true }) : json({ error: "A newer one is already here." }, 409);
  }
  if (path === "/v1/inbox" && m === "POST") {
    if (me !== "phone") return json({ error: "Not allowed." }, 403); const b = await body(request); if (!b || !/^[a-z0-9-]{8,64}$/.test(b.id || "")) return json({ error: "Bad request." }, 400);
    const n = await db.prepare("SELECT COUNT(*) n FROM inbox").first(); if (n.n >= WAITING) return json({ error: "The PC has too much waiting already." }, 429);
    await db.prepare("INSERT INTO inbox(id,box,at) VALUES(?,?,?) ON CONFLICT(id) DO NOTHING").bind(b.id, b.box, Date.now()).run(); return json({ ok: true });
  }
  if (path === "/v1/inbox" && m === "GET") {
    if (me !== "pc") return json({ error: "Not allowed." }, 403); return json({ items: (await db.prepare("SELECT id, box, at FROM inbox ORDER BY at, id LIMIT 50").all()).results });
  }
  if (path.startsWith("/v1/inbox/") && m === "DELETE") {
    if (me !== "pc") return json({ error: "Not allowed." }, 403); await db.prepare("DELETE FROM inbox WHERE id=?").bind(decodeURIComponent(path.slice(10))).run(); return json({ ok: true });
  }
  if (path === "/v1/everything" && m === "DELETE") {
    if (me !== "pc") return json({ error: "Not allowed." }, 403); await db.batch([db.prepare("DELETE FROM inbox"), db.prepare("DELETE FROM snapshot")]); return json({ ok: true });
  }
  return json({ error: "Not found." }, 404);
}

export default {
  async fetch(request, env) {
    const path = new URL(request.url).pathname;
    if (path.startsWith("/v1/")) { try { return await api(request, env, path); } catch (e) { console.error(e); return json({ error: "Something went wrong." }, 500); } }
    const page = await env.ASSETS.fetch(request), h = new Headers(page.headers);
    h.set("content-security-policy", "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; font-src 'self'; connect-src 'self'; manifest-src 'self'; worker-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'");
    h.set("referrer-policy", "no-referrer"); h.set("x-content-type-options", "nosniff"); h.set("permissions-policy", "camera=(), microphone=(), geolocation=()");
    return new Response(page.body, { status: page.status, headers: h });
  },
};
