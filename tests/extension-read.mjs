// Runs the browser button's page reader in headless Chrome against stand-in pages. It proves the reader, not the live sites.
// node extension-read.mjs <empty profile folder> <output folder>
import { spawn } from "node:child_process"; import { existsSync, readFileSync, writeFileSync } from "node:fs"; import { join } from "node:path"; import { fileURLToPath } from "node:url";
const [profile, out] = process.argv.slice(2), wait = ms => new Promise(r => setTimeout(r, ms)), code = readFileSync(fileURLToPath(new URL("../extension/read.js", import.meta.url)), "utf8").replace("export ", "");
const exe = ["C:/Program Files/Google/Chrome/Application/chrome.exe", "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe"].find(existsSync), chrome = spawn(exe, ["--headless=new", "--remote-debugging-port=9334", "--user-data-dir=" + profile, "--no-first-run", "about:blank"], { stdio: "ignore" });
let failed = 0; const check = (w, ok) => { console.log((ok ? "ok    " : "FAIL  ") + w); if (!ok) failed++; };
const pages = [
  ["chatgpt.com", "<title>Kerning</title><nav>History</nav><div data-message-author-role=user>How tight should titles be?</div><div data-message-author-role=assistant><p>Tight, but <b>not touching</b>.</p><script>var x='hidden'</script></div>", r => r.recognised && r.source === "ChatGPT" && r.messages.length === 2 && r.messages[1].text === "Tight, but not touching."],
  ["claude.ai", "<div data-testid=user-message>नमस्ते</div><div class=font-claude-response><div class=font-claude-message>Hello</div></div>", r => r.source === "Claude" && r.messages.length === 2 && r.messages[0].text === "नमस्ते"],
  ["gemini.google.com", "<user-query>One</user-query><model-response>Two</model-response>", r => r.source === "Gemini" && r.messages[1].role === "assistant"],
  ["chatgpt.com", "<main>The site changed its markup</main>", r => !r.recognised && r.messages[0].role === "page" && r.messages[0].text.includes("changed")],
  ["blog.example", "<header>Menu</header><article>A useful post about lighting.</article>", r => !r.recognised && r.messages[0].text === "A useful post about lighting."],
];
try {
  let t; for (let i = 0; i < 60 && !t; i++) { await wait(200); try { t = (await (await fetch("http://127.0.0.1:9334/json")).json()).find(x => x.type === "page"); } catch { } }
  const ws = new WebSocket(t.webSocketDebuggerUrl); await new Promise(r => ws.onopen = r); let n = 0; const open = new Map(); ws.onmessage = m => { const d = JSON.parse(m.data); open.get(d.id)?.(d); };
  const run = expression => new Promise(r => { open.set(++n, d => r(d.result?.result?.value ?? d)); ws.send(JSON.stringify({ id: n, method: "Runtime.evaluate", params: { expression, returnByValue: true } })); });
  for (const [host, html, ok] of pages) { await run(`document.documentElement.innerHTML=${JSON.stringify(html)};0`); const r = await run(`(${code.trim().replace(/^[\s\S]*?function/, "function")})(${JSON.stringify(host)})`); const good = !!r.messages && ok(r); check(`${host}: ${r.source}, ${r.messages?.length} parts`, good); if (!good) console.log(JSON.stringify(r).slice(0, 400)); if (host === "claude.ai") writeFileSync(join(out, "saved-page.json"), JSON.stringify({ ...r, url: "https://claude.ai/chat/x" })); }
  ws.close();
} finally { chrome.kill(); }
console.log(failed ? `${failed} failed` : "all passed"); process.exit(failed ? 1 : 0);
