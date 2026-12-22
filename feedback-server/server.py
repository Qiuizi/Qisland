#!/usr/bin/env python3
"""Qisland 反馈服务：单文件、仅标准库（http.server + sqlite3）、容器友好。

设计原则：
- 公开提交接口与管理接口严格分离（/v1/* 公开、/admin/* 需要 Bearer Token）；
- 幂等：Idempotency-Key 重复提交返回 409，不产生重复行；
- 限流：每 IP 每分钟 5 条公开提交（内存滑动窗口，重启清零，不落盘）；
- 最小化收集：不记录原始 IP（只保留每 IP 每分钟的计数器，进程内、重启即失）；
- 安全处理：入库前清洗字段，导出 CSV 时防公式注入（前缀 ' 转义）；
- 备份：提供管理端 /admin/export 备份接口 + 本地 data/feedback.db；
- 日志脱敏：只记方法、路径、状态码，不记查询串和 body。

用法：  python3 server.py            # 环境变量见下方 FEEDBACK_* 定义
环境变量：
  FEEDBACK_DB        SQLite 路径，默认 /data/feedback.db
  FEEDBACK_ADMIN_KEY 管理端 Bearer Token（必填，否则管理接口全部 401）
  FEEDBACK_PORT      监听端口，默认 8080
"""
import hashlib
import hmac
import json
import os
import sqlite3
import threading
import time
from pathlib import Path
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

DB_PATH = os.environ.get("FEEDBACK_DB", "/data/feedback.db")
ADMIN_KEY = os.environ.get("FEEDBACK_ADMIN_KEY", "")
HOST = os.environ.get("FEEDBACK_HOST", "127.0.0.1")
PORT = int(os.environ.get("FEEDBACK_PORT", "8080"))
CORS_ORIGINS = {o.strip() for o in os.environ.get("FEEDBACK_CORS_ORIGINS", "https://qiuizi.github.io").split(",") if o.strip()}
MAX_BODY = 8 * 1024          # 请求体上限
MAX_NOTE = 1000              # 正文字符上限
RATE_LIMIT = int(os.environ.get("FEEDBACK_RATE_LIMIT", "5"))  # 每 IP 每分钟公开提交数
RATE_WINDOW = 60

KINDS = {"rating", "suggestion", "bug", "performance", "ui", "plugin", "other"}
SOURCES = {"app-invite", "app-manual", "web", "survey"}

_SCHEMA = """
CREATE TABLE IF NOT EXISTS feedback (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    created_at TEXT NOT NULL,
    idempotency_key TEXT NOT NULL UNIQUE,
    app_version TEXT NOT NULL,
    kind TEXT NOT NULL,
    stars INTEGER,
    tags TEXT NOT NULL DEFAULT '',
    note TEXT,
    source TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'pending',
    admin_note TEXT NOT NULL DEFAULT '',
    linked_version TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS idx_feedback_created ON feedback(created_at);
CREATE INDEX IF NOT EXISTS idx_feedback_status ON feedback(status);
"""

STATUSES = {"pending", "confirmed", "planned", "developing", "resolved", "rejected", "duplicate"}


def db() -> sqlite3.Connection:
    conn = sqlite3.connect(DB_PATH, timeout=10)
    conn.row_factory = sqlite3.Row
    conn.execute("PRAGMA journal_mode=WAL")
    conn.execute("PRAGMA busy_timeout=8000")
    return conn


def init_db():
    os.makedirs(os.path.dirname(DB_PATH) or ".", exist_ok=True)
    with db() as conn:
        conn.executescript(_SCHEMA)


def clean_text(value, limit, allow_newlines=False):
    if value is None:
        return None
    if not isinstance(value, str):
        return None
    out = []
    for ch in value.strip():
        code = ord(ch)
        if code in (0x09, 0x0A, 0x0D) and allow_newlines:
            out.append(ch)
        elif code < 0x20 or code == 0x7F:
            continue
        else:
            out.append(ch)
        if len(out) >= limit:
            break
    text = "".join(out).rstrip()
    return text or None


def sanitize(row: dict) -> dict:
    """入库前的最终清洗：长度、枚举、类型全部钳位。"""
    row["app_version"] = clean_text(row.get("app_version"), 32) or "unknown"
    row["kind"] = row["kind"] if row.get("kind") in KINDS else "other"
    stars = row.get("stars")
    row["stars"] = stars if isinstance(stars, int) and 1 <= stars <= 5 else None
    tags = row.get("tags") or []
    if not isinstance(tags, list):
        tags = []
    row["tags"] = ",".join(
        t for t in (clean_text(str(tag), 40) for tag in tags[:8]) if t
    )
    row["note"] = clean_text(row.get("note"), MAX_NOTE, allow_newlines=True)
    row["source"] = row["source"] if row.get("source") in SOURCES else "web"
    row["idempotency_key"] = clean_text(row.get("idempotency_key"), 64) or ""
    return row


class RateLimiter:
    """内存滑动窗口：每 IP 每分钟 RATE_LIMIT 条。不落盘，重启清零。"""

    def __init__(self):
        self._hits: dict[str, list[float]] = {}
        self._lock = threading.Lock()

    def allow(self, client_key: str) -> bool:
        now = time.time()
        with self._lock:
            window = [t for t in self._hits.get(client_key, []) if now - t < RATE_WINDOW]
            if len(window) >= RATE_LIMIT:
                self._hits[client_key] = window
                return False
            window.append(now)
            self._hits[client_key] = window
            # 顺手清理过期 IP，防止内存增长
            if len(self._hits) > 10_000:
                cutoff = now - RATE_WINDOW
                for k in [k for k, v in self._hits.items() if not v or v[-1] < cutoff]:
                    self._hits.pop(k, None)
            return True


RATE = RateLimiter()


def csv_cell(value) -> str:
    """CSV 防公式注入：以 = + - @ 或制表/回车开头（含前导空白）的单元格前加单引号；引号翻倍。"""
    text = "" if value is None else str(value)
    stripped = text.lstrip(" \t\r")
    if text.startswith(("=", "+", "-", "@", "\t", "\r")) or stripped.startswith(("=", "+", "-", "@")):
        text = "'" + text
    if '"' in text or "," in text or "\n" in text or "\r" in text:
        text = '"' + text.replace('"', '""') + '"'
    return text


class Handler(BaseHTTPRequestHandler):
    server_version = "qisland-feedback/1.0"
    protocol_version = "HTTP/1.1"

    def log_message(self, format, *args):  # noqa: A002 - 签名须与基类一致
        # 脱敏：不打印访问日志（基类默认会把查询串写进 stderr）
        pass

    def _client_key(self) -> str:
        # 不存原始 IP：哈希成短的进程内键，仅用于限流计数，重启即失效。
        peer = self.client_address[0] if self.client_address else "unknown"
        return hashlib.sha256(peer.encode()).hexdigest()[:16]

    def _json_body(self) -> dict | None:
        raw_len = self.headers.get("Content-Length") or "0"
        try:
            length = int(raw_len)
        except ValueError:
            return None
        if length <= 0 or length > MAX_BODY:
            return None
        try:
            data = json.loads(self.rfile.read(length).decode("utf-8", errors="replace"))
            return data if isinstance(data, dict) else None
        except (json.JSONDecodeError, UnicodeDecodeError):
            return None

    def _cors_headers(self):
        origin = self.headers.get("Origin") or ""
        if origin and origin in CORS_ORIGINS:
            self.send_header("Access-Control-Allow-Origin", origin)
            self.send_header("Vary", "Origin")
            self.send_header("Access-Control-Allow-Methods", "POST, OPTIONS")
            self.send_header("Access-Control-Allow-Headers", "Content-Type, Idempotency-Key")
            self.send_header("Access-Control-Max-Age", "600")

    def _send(self, code: int, payload: dict | None = None, body: bytes | None = None,
              content_type: str = "application/json; charset=utf-8", cors: bool = False,
              csp: str | None = None):
        if payload is not None:
            body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body or b"")))
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("X-Frame-Options", "DENY")
        self.send_header("Referrer-Policy", "no-referrer")
        self.send_header("Cache-Control", "no-store")
        if csp:
            self.send_header("Content-Security-Policy", csp)
        if cors:
            self._cors_headers()
        # 只对真正的拒绝响应断开连接；409 幂等命中保持 keep-alive，避免客户端读到半截响应
        if code in (HTTPStatus.UNAUTHORIZED, HTTPStatus.FORBIDDEN, HTTPStatus.TOO_MANY_REQUESTS):
            self.send_header("Connection", "close")
            self.close_connection = True
        self.end_headers()
        if body:
            self.wfile.write(body)

    # ───── 路由 ─────
    def do_OPTIONS(self):
        path = self.path.split("?", 1)[0]
        if path in ("/v1/feedback/web", "/v1/feedback"):
            self._send(204, body=b"", cors=True)
            return
        self._send(404, {"error": "not_found"})

    def do_GET(self):
        path = self.path.split("?", 1)[0]
        if path == "/v1/health":
            try:
                with db() as conn:
                    conn.execute("SELECT 1").fetchone()
                self._send(200, {"ok": True})
            except sqlite3.Error:
                self._send(200, {"ok": False})
            return
        if path == "/admin":
            # 管理页：静态 HTML，密钥由页面里的管理接口逐次校验
            html_path = Path(__file__).with_name("admin.html")
            try:
                body = html_path.read_bytes()
            except OSError:
                self._send(404, {"error": "not_found"})
                return
            self._send(
                200, body=body, content_type="text/html; charset=utf-8",
                csp="default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'",
            )
            return
        if path.startswith("/admin/"):
            self._admin(path)
            return
        self._send(404, {"error": "not_found"})

    def do_POST(self):
        path = self.path.split("?", 1)[0]
        if path == "/v1/feedback":
            self._submit()
            return
        if path == "/v1/feedback/web":
            self._submit_web()
            return
        if path.startswith("/admin/"):
            self._send(405, {"error": "method_not_allowed"})
            return
        self._send(404, {"error": "not_found"})

    def do_PATCH(self):
        path = self.path.split("?", 1)[0]
        if path.startswith("/admin/"):
            self._admin(path)
            return
        self._send(404, {"error": "not_found"})

    # ───── 公开提交 ─────
    def _submit_common(self, source_override: str | None, cors: bool = False):
        if not RATE.allow(self._client_key()):
            self._send(429, {"error": "rate_limited"}, cors=cors)
            return
        data = self._json_body()
        if data is None:
            self._send(400, {"error": "bad_request"}, cors=cors)
            return
        if source_override:
            data["source"] = source_override
        # 同时兼容请求头 Idempotency-Key 与 JSON 字段
        idem = data.get("idempotency_key") or self.headers.get("Idempotency-Key")
        row = sanitize({
            "idempotency_key": idem,
            "app_version": data.get("app_version"),
            "kind": data.get("kind"),
            "stars": data.get("stars"),
            "tags": data.get("tags"),
            "note": data.get("note"),
            "source": data.get("source"),
        })
        if not row["idempotency_key"]:
            self._send(422, {"error": "missing_idempotency_key"}, cors=cors)
            return
        # 星级或正文或标签至少一项
        if row["stars"] is None and row["note"] is None and not row["tags"]:
            self._send(422, {"error": "empty_feedback"}, cors=cors)
            return
        try:
            with db() as conn:
                conn.execute(
                    "INSERT INTO feedback (created_at, idempotency_key, app_version, kind, stars, tags, note, source)"
                    " VALUES (datetime('now'), ?, ?, ?, ?, ?, ?, ?)",
                    (row["idempotency_key"], row["app_version"], row["kind"],
                     row["stars"], row["tags"], row["note"], row["source"]),
                )
            self._send(201, {"ok": True}, cors=cors)
        except sqlite3.IntegrityError:
            self._send(409, {"ok": True, "duplicate": True}, cors=cors)
        except sqlite3.Error:
            self._send(500, {"error": "storage"}, cors=cors)

    def _submit(self):
        self._submit_common(None, cors=True)

    def _submit_web(self):
        # 网页问卷提交：来源固定为 web，防止伪造其他来源
        self._submit_common("web", cors=True)

    # ───── 管理端 ─────
    def _authorized(self) -> bool:
        if not ADMIN_KEY:
            return False
        header = self.headers.get("Authorization") or ""
        return hmac.compare_digest(header, "Bearer " + ADMIN_KEY)

    def _admin(self, path: str):
        if not self._authorized():
            self._send(401, {"error": "unauthorized"})
            return
        sub = path[len("/admin/"):]
        if sub == "stats" and self.command == "GET":
            self._stats()
        elif sub == "list" and self.command == "GET":
            self._list()
        elif sub == "export" and self.command == "GET":
            self._export()
        elif sub == "status" and self.command == "PATCH":
            self._patch()
        else:
            self._send(404, {"error": "not_found"})

    def _query_params(self) -> dict:
        from urllib.parse import parse_qs, urlsplit
        qs = parse_qs(urlsplit(self.path).query)
        return {k: v[0] for k, v in qs.items() if v}

    def _stats(self):
        with db() as conn:
            total = conn.execute("SELECT COUNT(*) c FROM feedback").fetchone()["c"]
            d7 = conn.execute("SELECT COUNT(*) c FROM feedback WHERE created_at >= datetime('now','-7 days')").fetchone()["c"]
            d30 = conn.execute("SELECT COUNT(*) c FROM feedback WHERE created_at >= datetime('now','-30 days')").fetchone()["c"]
            rated = conn.execute("SELECT COUNT(*) c, AVG(stars) a FROM feedback WHERE stars IS NOT NULL").fetchone()
            dist = conn.execute(
                "SELECT stars, COUNT(*) c FROM feedback WHERE stars IS NOT NULL GROUP BY stars ORDER BY stars").fetchall()
            by_version = conn.execute(
                "SELECT app_version, COUNT(*) c FROM feedback GROUP BY app_version ORDER BY c DESC LIMIT 20").fetchall()
            by_kind = conn.execute(
                "SELECT kind, COUNT(*) c FROM feedback GROUP BY kind ORDER BY c DESC").fetchall()
            tag_counts = conn.execute("SELECT tags FROM feedback WHERE tags != ''").fetchall()
            recent = conn.execute(
                "SELECT id, created_at, app_version, kind, stars, tags, note, source, status"
                " FROM feedback ORDER BY id DESC LIMIT 20").fetchall()
        tag_freq: dict[str, int] = {}
        for r in tag_counts:
            for t in (r["tags"] or "").split(","):
                if t:
                    tag_freq[t] = tag_freq.get(t, 0) + 1
        top_tags = sorted(tag_freq.items(), key=lambda kv: -kv[1])[:10]
        self._send(200, {
            "total": total,
            "last7days": d7,
            "last30days": d30,
            "ratedCount": rated["c"] or 0,
            "averageStars": round(rated["a"], 2) if rated["a"] is not None else None,
            "starDistribution": {str(r["stars"]): r["c"] for r in dist},
            "byVersion": {r["app_version"]: r["c"] for r in by_version},
            "byKind": {r["kind"]: r["c"] for r in by_kind},
            "topTags": [{"tag": t, "count": c} for t, c in top_tags],
            "recent": [dict(r) for r in recent],
        })

    def _list(self):
        q = self._query_params()
        try:
            page = max(1, min(500, int(q.get("page", "1") or 1)))
            per_page = max(1, min(100, int(q.get("perPage", "50") or 50)))
        except ValueError:
            self._send(400, {"error": "bad_pagination"})
            return
        status = q.get("status")
        kind = q.get("kind")
        version = q.get("version")
        search = q.get("q")
        where, args = ["1=1"], []
        if status in STATUSES:
            where.append("status = ?"); args.append(status)
        if kind in KINDS:
            where.append("kind = ?"); args.append(kind)
        if version:
            where.append("app_version = ?"); args.append(clean_text(version, 32))
        if search:
            like = f"%{clean_text(search, 80) or ''}%"
            where.append("(note LIKE ? OR tags LIKE ? OR admin_note LIKE ?)")
            args += [like, like, like]
        clause = " AND ".join(where)
        with db() as conn:
            total = conn.execute(f"SELECT COUNT(*) c FROM feedback WHERE {clause}", args).fetchone()["c"]
            rows = conn.execute(
                f"SELECT * FROM feedback WHERE {clause} ORDER BY id DESC LIMIT ? OFFSET ?",
                args + [per_page, (page - 1) * per_page]).fetchall()
        self._send(200, {"total": total, "page": page, "perPage": per_page,
                         "items": [dict(r) for r in rows]})

    def _patch(self):
        # /admin/status?id=123  body: {"status": "...", "adminNote": "...", "linkedVersion": "..."}
        q = self._query_params()
        try:
            fid = int(q.get("id", ""))
        except ValueError:
            self._send(400, {"error": "bad_id"})
            return
        data = self._json_body()
        if data is None:
            self._send(400, {"error": "bad_request"})
            return
        sets, args = [], []
        if "status" in data:
            if data["status"] not in STATUSES:
                self._send(422, {"error": "invalid_status"})
                return
            sets.append("status = ?"); args.append(data["status"])
        if "adminNote" in data:
            sets.append("admin_note = ?"); args.append(clean_text(data.get("adminNote"), 500, allow_newlines=True) or "")
        if "linkedVersion" in data:
            sets.append("linked_version = ?"); args.append(clean_text(data.get("linkedVersion"), 32) or "")
        if not sets:
            self._send(422, {"error": "nothing_to_update"})
            return
        args.append(fid)
        with db() as conn:
            cur = conn.execute(f"UPDATE feedback SET {', '.join(sets)} WHERE id = ?", args)
            if cur.rowcount == 0:
                self._send(404, {"error": "not_found"})
                return
        self._send(200, {"ok": True})

    def _export(self):
        import csv
        import io
        out = io.StringIO()
        writer = csv.writer(out)
        writer.writerow(["id", "created_at", "app_version", "kind", "stars", "tags",
                         "note", "source", "status", "admin_note", "linked_version"])
        with db() as conn:
            for r in conn.execute("SELECT * FROM feedback ORDER BY id"):
                writer.writerow([csv_cell(r[c]) for c in
                                 ("id", "created_at", "app_version", "kind", "stars", "tags",
                                  "note", "source", "status", "admin_note", "linked_version")])
        body = out.getvalue().encode("utf-8-sig")
        self._send(200, body=body, content_type="text/csv; charset=utf-8")


def main():
    if not ADMIN_KEY:
        raise SystemExit("必须设置 FEEDBACK_ADMIN_KEY（管理端凭据），否则拒绝启动。")
    init_db()
    server = ThreadingHTTPServer((HOST, PORT), Handler)
    print(f"feedback service listening on {HOST}:{PORT}")
    server.serve_forever()


if __name__ == "__main__":
    main()
