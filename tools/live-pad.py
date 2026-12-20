#!/usr/bin/env python3
"""
live-pad：本机双向实时编辑页。

用途：两个人（人或 AI）改同一个 HTML/CSS 文件，改完立刻在右边看到渲染。
  · 浏览器打开 http://127.0.0.1:7788
  · 左侧选文件，中间是源码（可改，自动保存），右侧是实时渲染
  · 任何一方改文件（编辑器/别的工具/AI），页面 1 秒内自动刷新

只用标准库，不装依赖。目录：ui-lab/（相对于仓库根）
"""
from __future__ import annotations

import json
import os
import threading
import time
import webbrowser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse

ROOT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "ui-lab")
PORT = 7788
EXTS = {".html", ".css", ".js", ".svg"}


APP_UI = os.path.join(os.path.dirname(ROOT), "src", "DD2OutfitEditor", "wwwroot", "ui")


def sync_from_app() -> None:
    """把仓库里的真实 tokens/controls 同步进 ui-lab，避免两份各改各的。"""
    for name in ("tokens.css", "controls.css"):
        src = os.path.join(APP_UI, name)
        dst = os.path.join(ROOT, name)
        if not os.path.isfile(src):
            continue
        if os.path.isfile(dst) and os.path.getmtime(dst) >= os.path.getmtime(src):
            continue
        try:
            with open(src, "rb") as fh:
                data = fh.read()
            with open(dst, "wb") as fh:
                fh.write(data)
            print("synced " + name, flush=True)
        except Exception as e:
            print("sync %s failed: %s" % (name, e), flush=True)


def list_files() -> list[dict]:
    out = []
    if not os.path.isdir(ROOT):
        return out
    for dirpath, _dirnames, filenames in os.walk(ROOT):
        for name in sorted(filenames):
            if os.path.splitext(name)[1].lower() not in EXTS:
                continue
            full = os.path.join(dirpath, name)
            rel = os.path.relpath(full, ROOT).replace("\\", "/")
            out.append({"name": rel, "mtime": os.path.getmtime(full), "size": os.path.getsize(full)})
    out.sort(key=lambda f: f["name"])
    return out


def safe_path(rel: str) -> str | None:
    """只允许访问 ROOT 内的文件。"""
    full = os.path.abspath(os.path.join(ROOT, rel))
    if not full.startswith(os.path.abspath(ROOT) + os.sep):
        return None
    return full


INDEX = """<!DOCTYPE html>
<html lang="zh-CN"><head><meta charset="utf-8"><title>live-pad</title>
<style>
  :root{--bg:#14161a;--bg1:#1b1e24;--bg2:#111419;--line:#303642;--fg:#d7dae0;--dim:#9aa3b2;--accent:#4b7fb8}
  *{box-sizing:border-box}
  html,body{height:100%;margin:0}
  body{display:flex;flex-direction:column;background:var(--bg);color:var(--fg);
       font:12px/1.5 "Segoe UI","Microsoft YaHei",sans-serif}
  header{flex:none;display:flex;align-items:center;gap:8px;padding:6px 10px;background:var(--bg1);border-bottom:1px solid var(--line)}
  header b{font-weight:600}
  #state{margin-left:auto;color:var(--dim)}
  main{flex:1;min-height:0;display:grid;grid-template-columns:200px minmax(0,1fr) minmax(0,1.2fr);gap:1px;background:var(--line)}
  body.wide main{grid-template-columns:200px 0 minmax(0,1fr)}
  body.wide section:nth-of-type(1){overflow:hidden;visibility:hidden}
  aside,section{background:var(--bg);min-width:0;min-height:0;display:flex;flex-direction:column}
  aside{overflow:auto;padding:6px}
  .file{padding:3px 6px;border-radius:4px;color:var(--dim);cursor:pointer;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
  .file:hover{background:#222834;color:var(--fg)}
  .file.on{background:#20364f;color:#dbe9ff}
  textarea{flex:1;width:100%;min-height:0;resize:none;border:0;outline:none;padding:8px;
           background:var(--bg2);color:var(--fg);font:12px/1.55 Consolas,"Cascadia Mono",monospace;tab-size:4}
  #devwrap{flex:1;position:relative;min-height:0;overflow:hidden;background:#0e1014}
  #view{position:absolute;left:0;top:0;width:1600px;height:900px;border:0;background:#0e1014;transform-origin:top left}
  .bar{flex:none;display:flex;gap:6px;align-items:center;padding:4px 8px;border-bottom:1px solid var(--line);color:var(--dim)}
  button{height:22px;padding:0 8px;border:0;border-radius:4px;background:#1b1e24;box-shadow:inset 0 0 0 1px var(--line);color:#c7cedb;font:inherit}
  button:hover{background:#222834}
  button.primary{background:#20364f;color:#dbe9ff;box-shadow:inset 0 0 0 1px var(--accent)}
</style></head>
<body>
<header>
  <b>live-pad</b><span id="path" style="color:var(--dim)">—</span>
  <span style="color:#5f6b7d">改左边 → 右边实时渲染；任何一方保存，这里 1 秒内同步</span>
  <span id="state">就绪</span>
</header>
<main>
  <aside id="files"></aside>
  <section>
    <div class="bar">
      <button class="primary" id="save">保存 (Ctrl+S)</button>
      <button id="reload">重新加载</button>
      <button id="wide" title="隐藏源码，只看 1600×900 渲染">只看预览</button>
      <span id="dirty" style="color:#d8a13a"></span>
    </div>
    <textarea id="src" spellcheck="false" placeholder="← 选个文件"></textarea>
  </section>
  <section>
    <div class="bar"><span id="mtime">—</span><span style="margin-left:auto">1600×900 基准</span></div>
    <div id="devwrap"><iframe id="view"></iframe></div>
  </section>
</main>
<script>
let cur = null, knownMtime = 0, dirty = false, timer = null, poll = null;
const $ = s => document.querySelector(s);
const src = $('#src'), view = $('#view');

function setState(t, warn) { $('#state').textContent = t; $('#state').style.color = warn ? '#d8a13a' : '#9aa3b2'; }

async function loadList() {
  const r = await fetch('/api/files'); const files = await r.json();
  $('#files').innerHTML = '';
  for (const f of files) {
    const d = document.createElement('div');
    d.className = 'file' + (f.name === cur ? ' on' : '');
    d.textContent = f.name; d.title = f.name;
    d.onclick = () => open(f.name);
    $('#files').appendChild(d);
  }
  return files;
}

async function open(name) {
  cur = name; dirty = false;
  const r = await fetch('/api/file?name=' + encodeURIComponent(name));
  const j = await r.json();
  src.value = j.content; knownMtime = j.mtime;
  $('#path').textContent = name;
  render();
  await loadList();
}

function fit() {
  const wrap = $('#devwrap');
  const s = Math.min(wrap.clientWidth / 1600, wrap.clientHeight / 900);
  view.style.transform = 'scale(' + s + ')';
}
window.addEventListener('resize', fit);

function render() {
  if (!cur) return;
  view.src = '/lab/' + encodeURIComponent(cur) + '?t=' + Date.now();
  $('#mtime').textContent = '修改于 ' + new Date(knownMtime * 1000).toLocaleTimeString();
  fit();
}

async function save() {
  if (!cur) return;
  const r = await fetch('/api/file', { method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name: cur, content: src.value }) });
  const j = await r.json();
  if (j.ok) { knownMtime = j.mtime; dirty = false; $('#dirty').textContent = ''; setState('已保存 ' + new Date().toLocaleTimeString()); render(); }
  else setState('保存失败: ' + j.error, true);
}

src.addEventListener('input', () => { dirty = true; $('#dirty').textContent = '未保存'; clearTimeout(timer); timer = setTimeout(save, 1200); });
src.addEventListener('keydown', e => { if ((e.ctrlKey || e.metaKey) && e.key === 's') { e.preventDefault(); save(); } });
$('#save').onclick = save;
$('#reload').onclick = () => cur && open(cur);
$('#wide').onclick = () => {
  document.body.classList.toggle('wide');
  const on = document.body.classList.contains('wide');
  $('#wide').textContent = on ? '显示源码' : '只看预览';
  $('#wide').classList.toggle('primary', on);
  requestAnimationFrame(() => requestAnimationFrame(fit));
};

async function watch() {
  if (!cur) return;
  const r = await fetch('/api/file?name=' + encodeURIComponent(cur));
  const j = await r.json();
  if (j.mtime > knownMtime + 0.0005) {
    knownMtime = j.mtime;
    if (!dirty) { src.value = j.content; setState('外部改动已同步 ' + new Date().toLocaleTimeString()); render(); }
    else { render(); setState('磁盘已变，但你这里有未保存修改', true); }
  }
  await loadList();
}

(async () => { const fs = await loadList(); const pick = fs.find(x => x.name === 'frame.html') || fs.find(x => x.name.endsWith('.html')) || fs[0]; if (pick) await open(pick.name); poll = setInterval(watch, 1000); })();
</script>
</body></html>
"""


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, format, *args):  # noqa: A002 - 基类签名，保持安静
        pass

    def _send(self, code: int, body: bytes, ctype: str):
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(body)

    def _json(self, obj, code: int = 200):
        self._send(code, json.dumps(obj, ensure_ascii=False).encode("utf-8"), "application/json; charset=utf-8")

    def do_GET(self):
        url = urlparse(self.path)
        path = url.path

        if path == "/":
            return self._send(200, INDEX.encode("utf-8"), "text/html; charset=utf-8")

        if path == "/api/files":
            return self._json(list_files())

        if path == "/api/file":
            name = (parse_qs(url.query).get("name") or [""])[0]
            full = safe_path(name)
            if not full or not os.path.isfile(full):
                return self._json({"error": "not_found"}, 404)
            with open(full, "r", encoding="utf-8", errors="replace") as fh:
                content = fh.read()
            return self._json({"name": name, "content": content, "mtime": os.path.getmtime(full)})

        if path.startswith("/lab/"):
            rel = path[len("/lab/"):]
            full = safe_path(rel)
            if not full or not os.path.isfile(full):
                return self._send(404, b"not found", "text/plain")
            ctype = {".html": "text/html; charset=utf-8", ".css": "text/css; charset=utf-8",
                     ".js": "application/javascript; charset=utf-8", ".svg": "image/svg+xml"}.get(
                os.path.splitext(full)[1].lower(), "application/octet-stream")
            with open(full, "rb") as fh:
                return self._send(200, fh.read(), ctype)

        return self._send(404, b"not found", "text/plain")

    def do_POST(self):
        url = urlparse(self.path)
        if url.path != "/api/file":
            return self._json({"ok": False, "error": "not_found"}, 404)
        try:
            length = int(self.headers.get("Content-Length") or 0)
            data = json.loads(self.rfile.read(length) or b"{}")
            name = data.get("name") or ""
            full = safe_path(name)
            if not full:
                return self._json({"ok": False, "error": "bad_path"}, 400)
            os.makedirs(os.path.dirname(full), exist_ok=True)
            with open(full, "w", encoding="utf-8", newline="\n") as fh:
                fh.write(data.get("content") or "")
            return self._json({"ok": True, "mtime": os.path.getmtime(full)})
        except Exception as e:
            return self._json({"ok": False, "error": str(e)}, 500)


def main():
    os.makedirs(ROOT, exist_ok=True)
    sync_from_app()
    srv = ThreadingHTTPServer(("127.0.0.1", PORT), Handler)
    print(f"live-pad on http://127.0.0.1:{PORT}  (dir: {ROOT})", flush=True)
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
