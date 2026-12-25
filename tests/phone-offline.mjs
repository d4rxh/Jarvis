// Drives the phone page in a separate headless Chrome: add while online, then with the server gone, then back again.
// node phone-offline.mjs <pairing link> <pcHash> <phoneHash> <empty profile folder>   (starts and stops the node itself)
import { spawn } from "node:child_process"; import { existsSync } from "node:fs"; import { fileURLToPath } from "node:url";
const [link, pc, phone, profile] = process.argv.slice(2), url = new URL(link), wait = ms => new Promise(r => setTimeout(r, ms));
const serve = async () => { const p = spawn("node", [fileURLToPath(new URL("../cloud/serve.mjs", import.meta.url)), url.port, pc, phone], { stdio: ["pipe", "pipe", "inherit"] }); await new Promise(r => p.stdout.once("data", r)); return p; };
const exe = ["C:/Program Files/Google/Chrome/Application/chrome.exe", "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe"].find(existsSync);
let node = await serve(); const chrome = spawn(exe, ["--headless=new", "--remote-debugging-port=9333", "--user-data-dir=" + profile, "--no-first-run", "--window-size=390,844", "about:blank"], { stdio: "ignore" });
let failed = 0; const check = (what, ok) => { console.log((ok ? "ok    " : "FAIL  ") + what); if (!ok) failed++; };
try {
  let t; for (let i = 0; i < 60 && !t; i++) { await wait(200); try { t = (await (await fetch("http://127.0.0.1:9333/json")).json()).find(x => x.type === "page"); } catch { } }
  const ws = new WebSocket(t.webSocketDebuggerUrl); await new Promise(r => ws.onopen = r); let n = 0; const open = new Map(); ws.onmessage = m => { const d = JSON.parse(m.data); open.get(d.id)?.(d); };
  const send = (method, params = {}) => new Promise(r => { open.set(++n, r); ws.send(JSON.stringify({ id: n, method, params })); }), run = async e => (await send("Runtime.evaluate", { expression: e, awaitPromise: true, returnByValue: true })).result?.result?.value;
  const add = async text => { await run(`document.getElementById("text").value=${JSON.stringify(text)};document.getElementById("say").requestSubmit()`); await wait(700); };
  await send("Page.navigate", { url: link }); await wait(1500);
  check("the key is gone from the address", !(await run("location.href")).includes("k=")); check("the page controls its own offline copy", await run("navigator.serviceWorker.ready.then(()=>true)"));
  await add("Online item"); check("an item is sent at once", (await run("localStorage.queue")) === "[]");
  node.kill(); await wait(300); await send("Page.reload"); await wait(1500); check("the page opens with the server gone", (await run("document.getElementById('say') && document.getElementById('state').textContent")).startsWith("Offline"));
  await add("Offline item"); check("an item added offline is kept", (await run("localStorage.queue")).includes("Offline item")); check("and shown as waiting", (await run("document.getElementById('waiting').textContent")).includes("Offline item"));
  node = await serve(); await run("dispatchEvent(new Event('online'))"); await wait(900); check("it is sent when the server is back", (await run("localStorage.queue")) === "[]"); ws.close();
} finally { chrome.kill(); node.kill(); }
console.log(failed ? `${failed} failed` : "all passed"); process.exit(failed ? 1 : 0);
