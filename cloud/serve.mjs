// Runs the node on this PC with the same worker code, for tests and for trying the phone page. node serve.mjs <port> <pcHash> <phoneHash>
// D1 is stood in for by Node's own SQLite. It proves the code, not Cloudflare.
import { createServer } from "node:http"; import { DatabaseSync } from "node:sqlite"; import { readFileSync, existsSync } from "node:fs"; import { join, extname, normalize } from "node:path"; import { fileURLToPath } from "node:url"; import worker from "./worker.js";
const here = fileURLToPath(new URL(".", import.meta.url)), [port, PC_HASH, PHONE_HASH] = process.argv.slice(2), sql = new DatabaseSync(":memory:"); sql.exec(readFileSync(join(here, "schema.sql"), "utf8"));
const stmt = (q, a = []) => ({ bind: (...x) => stmt(q, x), first: async () => sql.prepare(q).get(...a) ?? null, all: async () => ({ results: sql.prepare(q).all(...a) }), run: async () => ({ meta: { changes: Number(sql.prepare(q).run(...a).changes) } }) });
const TYPES = { ".html": "text/html; charset=utf-8", ".js": "text/javascript", ".css": "text/css", ".svg": "image/svg+xml", ".ttf": "font/ttf", ".webmanifest": "application/manifest+json" };
const ASSETS = { async fetch(r) { const p = new URL(r.url).pathname, f = join(here, "app", normalize(p === "/" ? "index.html" : p)); return f.startsWith(join(here, "app")) && existsSync(f) ? new Response(readFileSync(f), { headers: { "content-type": TYPES[extname(f)] ?? "application/octet-stream" } }) : new Response("Not found", { status: 404 }); } };
const env = { DB: { prepare: q => stmt(q), batch: async s => Promise.all(s.map(x => x.run())) }, ASSETS, PC_HASH, PHONE_HASH };
const server = createServer(async (q, s) => {
  const parts = []; for await (const c of q) parts.push(c); const r = await worker.fetch(new Request(`http://localhost:${port}${q.url}`, { method: q.method, headers: q.headers, body: parts.length ? Buffer.concat(parts) : undefined }), env);
  s.writeHead(r.status, Object.fromEntries(r.headers)); s.end(Buffer.from(await r.arrayBuffer()));
}).listen(Number(port), "127.0.0.1", () => console.log("ready " + server.address().port)); process.stdin.on("end", () => process.exit()); process.stdin.resume();
