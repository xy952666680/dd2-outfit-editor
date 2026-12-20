#!/usr/bin/env python3
"""
最小 CDP 客户端：连到 DD2 的 WebView2 调试端口，执行一段 JS 并把结果打出来。

用法:
    # 1) 启动程序时加环境变量 DD2_WEBVIEW_DEBUG=1（会开 127.0.0.1:9222）
    # 2) python tools/cdp-eval.py "JSON.stringify({w:innerWidth,h:innerHeight})"
    #    python tools/cdp-eval.py -f probe.js        # 表达式写在文件里，避免命令行转义
    #    python tools/cdp-eval.py --port 9222 --list # 列出可连的页面

为什么不用 requests/websocket-client：这台机器上没装，而且只需要 evaluate 一条命令。
"""
import argparse
import base64
import json
import os
import socket
import sys
import urllib.request
from urllib.parse import urlparse


# ── HTTP ──────────────────────────────────────────────────────────
def http_json(port, path):
    with urllib.request.urlopen(f"http://127.0.0.1:{port}{path}", timeout=5) as r:
        return json.load(r)


def pick_target(port, match=None):
    pages = http_json(port, "/json")
    cands = [p for p in pages if p.get("type") == "page" and p.get("webSocketDebuggerUrl")]
    if match:
        cands = [p for p in cands if match in (p.get("url") or "")] or cands
    if not cands:
        raise SystemExit(f"没有可连的页面（端口 {port}）：{json.dumps(pages)[:400]}")
    return cands[0]


# ── WebSocket（最小实现：只收发文本帧）───────────────────────────
class WS:
    def __init__(self, url):
        u = urlparse(url)
        self.s = socket.create_connection((u.hostname, u.port or 80), timeout=15)
        key = base64.b64encode(os.urandom(16)).decode()
        req = (
            f"GET {u.path} HTTP/1.1\r\n"
            f"Host: {u.hostname}:{u.port}\r\n"
            "Upgrade: websocket\r\n"
            "Connection: Upgrade\r\n"
            f"Sec-WebSocket-Key: {key}\r\n"
            "Sec-WebSocket-Version: 13\r\n\r\n"
        )
        self.s.sendall(req.encode())
        buf = b""
        while b"\r\n\r\n" not in buf:
            chunk = self.s.recv(4096)
            if not chunk:
                raise SystemExit("握手时连接被关闭")
            buf += chunk
        head, self.buf = buf.split(b"\r\n\r\n", 1)
        status = head.split(b"\r\n")[0]
        if b"101" not in status:
            raise SystemExit("握手失败: " + status.decode(errors="replace"))

    def _recv(self, n):
        while len(self.buf) < n:
            chunk = self.s.recv(65536)
            if not chunk:
                raise SystemExit("连接被关闭")
            self.buf += chunk
        out, self.buf = self.buf[:n], self.buf[n:]
        return out

    def send(self, text):
        data = text.encode()
        n = len(data)
        hdr = bytearray([0x81])
        if n < 126:
            hdr.append(0x80 | n)
        elif n < 65536:
            hdr.append(0x80 | 126)
            hdr += n.to_bytes(2, "big")
        else:
            hdr.append(0x80 | 127)
            hdr += n.to_bytes(8, "big")
        mask = os.urandom(4)
        hdr += mask
        self.s.sendall(bytes(hdr) + bytes(b ^ mask[i % 4] for i, b in enumerate(data)))

    def recv(self):
        while True:
            b0, b1 = self._recv(2)
            opcode = b0 & 0x0F
            length = b1 & 0x7F
            if length == 126:
                length = int.from_bytes(self._recv(2), "big")
            elif length == 127:
                length = int.from_bytes(self._recv(8), "big")
            payload = self._recv(length)
            if opcode == 0x1:
                return payload.decode(errors="replace")
            if opcode == 0x8:
                raise SystemExit("服务器关闭了连接")
            # 0x9 ping / 0xA pong / 其他：忽略


def evaluate(ws, expr, msg_id=1):
    ws.send(json.dumps({
        "id": msg_id,
        "method": "Runtime.evaluate",
        "params": {"expression": expr, "awaitPromise": True, "returnByValue": True},
    }))
    while True:
        msg = json.loads(ws.recv())
        if msg.get("id") != msg_id:
            continue
        res = msg.get("result", {})
        if "exceptionDetails" in res:
            return {"error": res["exceptionDetails"].get("text"),
                    "detail": str(res["exceptionDetails"].get("exception", {}).get("description"))[:800]}
        return res.get("result", {}).get("value")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("expr", nargs="?", help="要执行的 JS 表达式")
    ap.add_argument("-f", "--file", help="从文件读表达式")
    ap.add_argument("--port", type=int, default=9222)
    ap.add_argument("--match", help="页面 URL 包含这个子串时优先")
    ap.add_argument("--list", action="store_true")
    args = ap.parse_args()

    if args.list:
        for p in http_json(args.port, "/json"):
            print(p.get("type"), "|", p.get("url"), "|", p.get("webSocketDebuggerUrl"))
        return

    expr = args.expr
    if args.file:
        expr = open(args.file, encoding="utf-8").read()
    if not expr:
        raise SystemExit("缺少表达式")

    target = pick_target(args.port, args.match)
    ws = WS(target["webSocketDebuggerUrl"])
    out = evaluate(ws, expr)
    print(json.dumps(out, ensure_ascii=False, indent=1) if not isinstance(out, str) else out)


if __name__ == "__main__":
    main()
