// Plays the phone with the page's own code. node phone.mjs <url> <key> <json item or ->  prints the opened snapshot
import { open } from "../cloud/app/box.js";
const [url, key, item] = process.argv.slice(2), box = await open(key), h = { authorization: "Bearer " + box.token };
if (item && item !== "-") { const q = JSON.parse(item); const r = await fetch(url + "/v1/inbox", { method: "POST", headers: h, body: JSON.stringify({ id: q.id, box: await box.seal("inbox:" + q.id, q) }) }); console.error(r.status); }
const r = await fetch(url + "/v1/snapshot", { headers: h }); if (r.ok) { const d = await r.json(); console.log(JSON.stringify(await box.unseal("snapshot:" + d.seq, d.box))); } else console.log("status " + r.status);
