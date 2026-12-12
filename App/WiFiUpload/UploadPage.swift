/// The page a computer's browser shows for Upload over Wi-Fi (#152): pick a folder, drop
/// books, watch them upload. Plain HTML and script, no outside files.
enum UploadPage {
    static let html = #"""
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Comic Reader · Upload</title>
<style>
  :root { color-scheme: light dark; --fg: #111; --bg: #fff; --muted: #777; --line: #ddd; --soft: #f4f4f4; }
  @media (prefers-color-scheme: dark) { :root { --fg: #f2f2f2; --bg: #111; --muted: #999; --line: #333; --soft: #1c1c1c; } }
  * { box-sizing: border-box; }
  body { margin: 0; font: 15px/1.45 -apple-system, BlinkMacSystemFont, "Segoe UI", system-ui, sans-serif; color: var(--fg); background: var(--bg); }
  main { max-width: 760px; margin: 0 auto; padding: 32px 20px 60px; }
  h1 { font-size: 26px; margin: 0 0 4px; }
  p.lead { color: var(--muted); margin: 0 0 24px; }
  .crumbs { display: flex; flex-wrap: wrap; gap: 4px; align-items: center; margin-bottom: 10px; }
  .crumbs button { border: 0; background: none; color: var(--fg); font: inherit; font-weight: 600; cursor: pointer; padding: 2px 4px; border-radius: 6px; }
  .crumbs button:hover { background: var(--soft); }
  .crumbs span { color: var(--muted); }
  #drop { border: 2px dashed var(--line); border-radius: 18px; padding: 40px 20px; text-align: center; cursor: pointer; transition: background .15s, border-color .15s; }
  #drop.over { background: var(--soft); border-color: var(--fg); }
  #drop strong { display: block; font-size: 18px; margin-bottom: 4px; }
  #drop small { color: var(--muted); }
  .row { display: flex; gap: 8px; margin: 14px 0 24px; }
  .btn { border: 1px solid var(--line); background: var(--bg); color: var(--fg); padding: 7px 14px; border-radius: 999px; font: inherit; cursor: pointer; }
  .btn:hover { background: var(--soft); }
  ul { list-style: none; margin: 0; padding: 0; }
  li { display: flex; align-items: center; gap: 10px; padding: 9px 4px; border-bottom: 1px solid var(--line); }
  li .name { flex: 1; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  li .meta { color: var(--muted); font-variant-numeric: tabular-nums; }
  li.folder { cursor: pointer; font-weight: 600; }
  li.folder:hover { background: var(--soft); }
  .bar { width: 120px; height: 6px; border-radius: 3px; background: var(--line); overflow: hidden; }
  .bar i { display: block; height: 100%; width: 0; background: var(--fg); }
  h2 { font-size: 15px; text-transform: uppercase; letter-spacing: .04em; color: var(--muted); margin: 28px 0 6px; }
  .error { color: #d33; }
</style>
</head>
<body>
<main>
  <h1>Upload to Comic Reader</h1>
  <p class="lead">Drop CBZ, CBR, CB7, CBT or PDF files below. Keep Upload over Wi-Fi open on your device until they finish.</p>
  <div class="crumbs" id="crumbs"></div>
  <div id="drop" tabindex="0">
    <strong>Drop books here</strong>
    <small>or click to choose files</small>
    <input id="picker" type="file" multiple accept=".cbz,.cbr,.cb7,.cbt,.zip,.rar,.7z,.tar,.pdf" hidden>
  </div>
  <div class="row"><button class="btn" id="newFolder">New Folder…</button></div>
  <h2 id="queueTitle" hidden>Uploads</h2>
  <ul id="queue"></ul>
  <h2>In this folder</h2>
  <ul id="list"></ul>
</main>
<script>
let folder = "";
const $ = id => document.getElementById(id);
const fmt = n => n < 1e6 ? (n / 1e3).toFixed(0) + " KB" : n < 1e9 ? (n / 1e6).toFixed(1) + " MB" : (n / 1e9).toFixed(2) + " GB";
const q = p => "path=" + encodeURIComponent(p);

async function load() {
  const crumbs = $("crumbs"); crumbs.innerHTML = "";
  const parts = folder ? folder.split("/") : [];
  const add = (label, path) => { const b = document.createElement("button"); b.textContent = label; b.onclick = () => go(path); crumbs.appendChild(b); };
  add("Library", "");
  parts.forEach((p, i) => { const s = document.createElement("span"); s.textContent = "›"; crumbs.appendChild(s); add(p, parts.slice(0, i + 1).join("/")); });
  const list = $("list"); list.innerHTML = "";
  try {
    const r = await fetch("/api/list?" + q(folder)); const data = await r.json();
    for (const f of data.folders) { const li = document.createElement("li"); li.className = "folder"; li.innerHTML = "<span>📁</span><span class=name></span>"; li.querySelector(".name").textContent = f; li.onclick = () => go(folder ? folder + "/" + f : f); list.appendChild(li); }
    for (const b of data.books) { const li = document.createElement("li"); li.innerHTML = "<span class=name></span><span class=meta></span>"; li.querySelector(".name").textContent = b.name; li.querySelector(".meta").textContent = fmt(b.size); list.appendChild(li); }
    if (!data.folders.length && !data.books.length) list.innerHTML = "<li class=meta>Empty</li>";
  } catch (e) { list.innerHTML = "<li class=error>Could not reach the device. Is Upload over Wi-Fi still open?</li>"; }
}
function go(path) { folder = path; load(); }

const waiting = []; let running = 0;
function enqueue(files) {
  $("queueTitle").hidden = false;
  for (const file of files) {
    const li = document.createElement("li");
    li.innerHTML = "<span class=name></span><span class=meta></span><span class=bar><i></i></span>";
    li.querySelector(".name").textContent = file.name;
    li.querySelector(".meta").textContent = fmt(file.size);
    $("queue").prepend(li);
    waiting.push({ file, li, target: folder });
  }
  pump();
}
function pump() {
  while (running < 2 && waiting.length) {
    const job = waiting.shift(); running++;
    const xhr = new XMLHttpRequest();
    xhr.open("PUT", "/api/upload?" + q(job.target) + "&name=" + encodeURIComponent(job.file.name));
    const bar = job.li.querySelector(".bar i"), meta = job.li.querySelector(".meta");
    xhr.upload.onprogress = e => { if (e.lengthComputable) bar.style.width = (100 * e.loaded / e.total) + "%"; };
    xhr.onload = () => { running--; if (xhr.status < 300) { bar.style.width = "100%"; meta.textContent = "Done"; if (job.target === folder) load(); } else { meta.textContent = xhr.responseText || "Failed"; meta.className = "meta error"; } pump(); };
    xhr.onerror = () => { running--; meta.textContent = "Failed"; meta.className = "meta error"; pump(); };
    xhr.send(job.file);
  }
}

const drop = $("drop"), picker = $("picker");
drop.onclick = () => picker.click();
picker.onchange = () => { enqueue(picker.files); picker.value = ""; };
drop.ondragover = e => { e.preventDefault(); drop.classList.add("over"); };
drop.ondragleave = () => drop.classList.remove("over");
drop.ondrop = e => { e.preventDefault(); drop.classList.remove("over"); enqueue(e.dataTransfer.files); };
$("newFolder").onclick = async () => {
  const name = prompt("Folder name"); if (!name) return;
  const path = folder ? folder + "/" + name : name;
  const r = await fetch("/api/mkdir?" + q(path), { method: "POST" });
  if (r.ok) go(path); else alert("Could not make the folder.");
};
load();
</script>
</body>
</html>
"""#
}
