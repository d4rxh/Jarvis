// Runs inside the page, once, when the button is pressed. Returns only what is already visible in the document.
export function readPage(host = location.hostname) {
  const text = e => (e.innerText ?? e.textContent ?? "").replace(/\n{3,}/g, "\n\n").trim();
  // Attributes these sites use today. They can change without notice, so a page that doesn't match is saved as plain text, and says so.
  const sites = [
    { name: "ChatGPT", at: /(^|\.)(chatgpt|chat\.openai)\.com$/, turns: "[data-message-author-role]", who: e => (e.dataset.messageAuthorRole === "user" ? "user" : "assistant") },
    { name: "Claude", at: /(^|\.)claude\.ai$/, turns: "[data-testid='user-message'], .font-claude-message, .font-claude-response", who: e => (e.matches("[data-testid='user-message']") ? "user" : "assistant") },
    { name: "Gemini", at: /(^|\.)gemini\.google\.com$/, turns: "user-query, model-response", who: e => (e.tagName.toLowerCase() === "user-query" ? "user" : "assistant") },
  ];
  const site = sites.find(s => s.at.test(host)); let messages = [];
  if (site) messages = [...document.querySelectorAll(site.turns)].filter((e, _, all) => !all.some(o => o !== e && o.contains(e))).map(e => ({ role: site.who(e), text: text(e) })).filter(m => m.text);
  const found = messages.length > 0; if (!found) messages = [{ role: "page", text: text(document.querySelector("main, article") ?? document.body) }];
  return { itachi: 1, url: location.origin + location.pathname, title: document.title || "Saved page", source: site?.name ?? host, at: new Date().toISOString(), recognised: found, messages };
}
