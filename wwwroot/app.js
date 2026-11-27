"use strict";

const $ = (id) => document.getElementById(id);

// ---------- helpers ----------

function escapeHtml(text) {
  return text.replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
}

// Small, safe Markdown subset for answers: paragraphs, bullet/numbered lists, **bold**, *italic*, `code`.
function renderMarkdown(text) {
  const inline = (s) => escapeHtml(s)
    .replace(/`([^`]+)`/g, "<code>$1</code>")
    .replace(/\*\*([^*]+)\*\*/g, "<strong>$1</strong>")
    .replace(/(^|[^*])\*([^*\s][^*]*)\*/g, "$1<em>$2</em>");

  const html = [];
  for (const block of text.trim().split(/\n\s*\n/)) {
    const lines = block.split("\n");
    if (lines.every((l) => /^\s*[-*•]\s+/.test(l))) {
      html.push("<ul>" + lines.map((l) => `<li>${inline(l.replace(/^\s*[-*•]\s+/, ""))}</li>`).join("") + "</ul>");
    } else if (lines.every((l) => /^\s*\d+[.)]\s+/.test(l))) {
      html.push("<ol>" + lines.map((l) => `<li>${inline(l.replace(/^\s*\d+[.)]\s+/, ""))}</li>`).join("") + "</ol>");
    } else {
      html.push(`<p>${lines.map(inline).join("<br>")}</p>`);
    }
  }
  return html.join("");
}

async function api(path, options = {}) {
  const response = await fetch(path, {
    headers: { "Content-Type": "application/json" },
    ...options,
  });
  const body = await response.json().catch(() => ({}));
  if (!response.ok) {
    throw new Error(body.detail || body.title || `Request failed (${response.status})`);
  }
  return body;
}

// ---------- chat ----------

const messagesEl = $("messages");
const inputEl = $("input");
const sendEl = $("send");
let history = [];
let busy = false;

function scrollToBottom() {
  messagesEl.scrollTop = messagesEl.scrollHeight;
}

function addMessage(kind, html) {
  $("empty").hidden = true;
  const msg = document.createElement("div");
  msg.className = `msg ${kind}`;
  msg.innerHTML = `<div class="bubble">${html}</div>`;
  messagesEl.appendChild(msg);
  scrollToBottom();
  return msg;
}

function addSources(msg, sources) {
  if (!sources.length) return;
  const details = document.createElement("details");
  details.className = "sources";
  details.innerHTML =
    `<summary>Based on ${sources.length} section${sources.length === 1 ? "" : "s"}</summary>` +
    "<ul>" +
    sources.map((s) => `
      <li>
        <div class="src-head">
          <span>${escapeHtml(s.file)}${s.section ? " › " + escapeHtml(s.section.split(" > ").slice(1).join(" › ") || s.section) : ""}</span>
          <span class="src-score" title="Cosine distance: lower is closer">${s.distance.toFixed(3)}</span>
        </div>
        <div class="src-body">${escapeHtml(s.content)}</div>
      </li>`).join("") +
    "</ul>";
  msg.appendChild(details);
}

function setBusy(value) {
  busy = value;
  sendEl.disabled = value;
  inputEl.disabled = value;
  if (!value) inputEl.focus();
}

async function send(text) {
  const message = text.trim();
  if (!message || busy) return;

  addMessage("user", escapeHtml(message));
  inputEl.value = "";
  autosize();
  setBusy(true);

  const typing = addMessage("bot", '<span class="typing"><span></span><span></span><span></span></span>');
  typing.querySelector(".bubble").style.padding = "0";

  try {
    const result = await api("/api/chat", {
      method: "POST",
      body: JSON.stringify({ message, history }),
    });
    typing.remove();
    const msg = addMessage("bot", renderMarkdown(result.answer));
    addSources(msg, result.sources);
    history.push({ role: "user", content: message }, { role: "assistant", content: result.answer });
  } catch (err) {
    typing.remove();
    addMessage("bot error", escapeHtml(`Sorry, something went wrong: ${err.message}`));
  } finally {
    setBusy(false);
    scrollToBottom();
  }
}

function autosize() {
  inputEl.style.height = "auto";
  inputEl.style.height = Math.min(inputEl.scrollHeight, 160) + "px";
  inputEl.style.overflowY = inputEl.scrollHeight > 160 ? "auto" : "hidden";
}

$("composer").addEventListener("submit", (e) => {
  e.preventDefault();
  send(inputEl.value);
});

inputEl.addEventListener("keydown", (e) => {
  if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
    e.preventDefault();
    send(inputEl.value);
  }
});
inputEl.addEventListener("input", autosize);

document.querySelectorAll(".chip").forEach((chip) =>
  chip.addEventListener("click", () => send(chip.textContent)));

$("new-chat").addEventListener("click", () => {
  if (busy) return;
  history = [];
  messagesEl.querySelectorAll(".msg").forEach((m) => m.remove());
  $("empty").hidden = false;
  inputEl.focus();
});

// ---------- knowledge base / ingestion ----------

const ingestEl = $("ingest");
const refreshEl = $("refresh");
const resultEl = $("ingest-result");

function fileStatus(f) {
  if (f.sections === 0 && f.toRemove === 0) return '<span class="pill muted">Empty</span>';
  if (f.toEmbed === 0 && f.toRemove === 0) return '<span class="pill ok">Up to date</span>';
  const parts = [];
  if (f.toEmbed) parts.push(`${f.toEmbed} to embed`);
  if (f.toRemove) parts.push(`${f.toRemove} to remove`);
  return `<span class="pill warn">${parts.join(" · ")}</span>`;
}

function setStatus(text, kind) {
  const el = $("kb-status");
  el.textContent = text;
  el.className = `pill ${kind}`;
}

async function loadKnowledge() {
  refreshEl.disabled = true;
  try {
    const kb = await api("/api/knowledge");
    $("kb-folder").textContent = kb.folder;
    $("stat-rows").textContent = kb.rowsInDatabase;
    $("stat-files").textContent = kb.files.length;

    $("kb-files").innerHTML = kb.files.map((f) => `
      <li>
        <div>
          <div class="file-name">${escapeHtml(f.source)}</div>
          <div class="file-meta">${f.sections} section${f.sections === 1 ? "" : "s"}</div>
        </div>
        ${fileStatus(f)}
      </li>`).join("") || '<li><span class="file-meta">No .md files found.</span></li>';

    const orphans = $("kb-orphans");
    orphans.hidden = kb.orphanRows === 0;
    orphans.textContent = `${kb.orphanRows} section(s) from deleted files will be removed.`;

    if (kb.isRunning) setStatus("Ingesting…", "muted");
    else if (kb.upToDate) setStatus("Up to date", "ok");
    else setStatus(`${kb.toEmbed + kb.toRemove} change${kb.toEmbed + kb.toRemove === 1 ? "" : "s"} pending`, "warn");
  } catch (err) {
    setStatus("Unavailable", "danger");
    showResult("error", "Could not read the knowledge base", err.message);
  } finally {
    refreshEl.disabled = false;
  }
}

function showResult(kind, title, detail) {
  resultEl.hidden = false;
  resultEl.className = `result ${kind}`;
  resultEl.innerHTML = `<strong>${escapeHtml(title)}</strong>${escapeHtml(detail)}`;
}

ingestEl.addEventListener("click", async () => {
  ingestEl.disabled = true;
  refreshEl.disabled = true;
  ingestEl.textContent = "Ingesting…";
  setStatus("Ingesting…", "muted");
  resultEl.hidden = true;

  try {
    const r = await api("/api/ingest", { method: "POST" });
    const time = new Date().toLocaleTimeString();
    showResult("ok", `Ingestion finished at ${time}`,
      `${r.added} added · ${r.unchanged} unchanged · ${r.removed} removed · ${(r.elapsedMs / 1000).toFixed(1)}s`);
  } catch (err) {
    showResult("error", "Ingestion failed", err.message);
  } finally {
    ingestEl.disabled = false;
    ingestEl.textContent = "Run ingestion";
    await loadKnowledge();
  }
});

refreshEl.addEventListener("click", loadKnowledge);

loadKnowledge();
inputEl.focus();
