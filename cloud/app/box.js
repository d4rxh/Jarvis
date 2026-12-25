// The same small box JARVIS uses on the PC: HKDF-SHA256 to separate the keys, AES-256-GCM to seal, and the
// purpose plus number of every message bound into it, so nothing can be replayed as something else.
const enc = new TextEncoder(), dec = new TextDecoder();
export const b64 = b => btoa(String.fromCharCode(...new Uint8Array(b))).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
export const raw = s => Uint8Array.from(atob(s.replace(/-/g, "+").replace(/_/g, "/")), c => c.charCodeAt(0));
export async function open(master) {
  const k = await crypto.subtle.importKey("raw", raw(master), "HKDF", false, ["deriveKey", "deriveBits"]);
  const of = info => ({ name: "HKDF", hash: "SHA-256", salt: new Uint8Array(32), info: enc.encode("itachi/v1/" + info) });
  const key = await crypto.subtle.deriveKey(of("box"), k, { name: "AES-GCM", length: 256 }, false, ["encrypt", "decrypt"]);
  return {
    token: b64(await crypto.subtle.deriveBits(of("phone"), k, 256)),
    async seal(about, o) { const iv = crypto.getRandomValues(new Uint8Array(12)), c = new Uint8Array(await crypto.subtle.encrypt({ name: "AES-GCM", iv, additionalData: enc.encode(about) }, key, enc.encode(JSON.stringify(o)))); const all = new Uint8Array(12 + c.length); all.set(iv); all.set(c, 12); return b64(all); },
    async unseal(about, box) { const a = raw(box); return JSON.parse(dec.decode(await crypto.subtle.decrypt({ name: "AES-GCM", iv: a.slice(0, 12), additionalData: enc.encode(about) }, key, a.slice(12)))); },
  };
}
