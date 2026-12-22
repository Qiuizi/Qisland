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
import ipaddress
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
# 默认不信任任何代理来源：只有显式配置 FEEDBACK_TRUSTED_PROXIES 后才采信 X-Forwarded-For，
# 避免直连客户端伪造 XFF 绕过限流。
TRUSTED_PROXIES_RAW = os.environ.get("FEEDBACK_TRUSTED_PROXIES", "")
MAX_BODY = 8 * 1024          # 请求体上限
MAX_NOTE = 1000              # 正文字符上限
MAX_TAGS = 32                # 标签数量上限（问卷多选不静默截断）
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
    linked_version TEXT NOT NULL DEFAULT '',
    content_hash TEXT NOT NULL DEFAULT '',
    content_hash_version INTEGER NOT NULL DEFAULT 0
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
        columns = {r["name"] for r in conn.execute("PRAGMA table_info(feedback)").fetchall()}
        if "content_hash" not in columns:
            conn.execute("ALTER TABLE feedback ADD COLUMN content_hash TEXT NOT NULL DEFAULT ''")
        if "content_hash_version" not in columns:
            conn.execute("ALTER TABLE feedback ADD COLUMN content_hash_version INTEGER NOT NULL DEFAULT 0")
        # 历史行只有语义哈希、无法证明原始字节：标记 version=0，重放一律按冲突处理。
        if "content_hash" not in columns:
            for row in conn.execute("SELECT * FROM feedback").fetchall():
                h = canonical_content_hash(dict(row))
                conn.execute("UPDATE feedback SET content_hash = ?, content_hash_version = 0 WHERE id = ?", (h, row["id"]))
        else:
            conn.execute("UPDATE feedback SET content_hash_version = 0 WHERE content_hash_version IS NULL OR content_hash_version NOT IN (0, 1)")


def canonical_content(row: dict) -> str:
    stars = row.get("stars")
    stars_text = "" if stars is None else str(stars)
    tags = row.get("tags") or ""
    if isinstance(tags, list):
        tags = ",".join(str(t) for t in tags)
    note = row.get("note") or ""
    return f"{row.get('app_version') or 'unknown'}\n{row.get('kind') or 'other'}\n{stars_text}\n{tags}\n{note}\n{row.get('source') or 'app-manual'}"


def canonical_content_hash(row: dict) -> str:
    return hashlib.sha256(canonical_content(row).encode("utf-8")).hexdigest()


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


class InvalidField(Exception):
    def __init__(self, error: str):
        super().__init__(error)
        self.error = error


def _encodable(text: str) -> bool:
    try:
        text.encode("utf-8")
        return True
    except UnicodeEncodeError:
        return False


def validate_row(data: dict, default_source: str) -> dict:
    """入库前的严格校验：类型、长度、枚举全部显式检查，非法请求 422 拒绝，
    不做隐式转换、截断或吞掉字段。"""

    def fail(error: str) -> None:
        raise InvalidField(error)

    key = data.get("idempotency_key")
    if not isinstance(key, str) or not (1 <= len(key) <= 64):
        fail("missing_idempotency_key")
    if key != key.strip() or any(ord(c) < 0x20 or ord(c) == 0x7F for c in key) or not _encodable(key):
        fail("invalid_idempotency_key")

    app_version = data.get("app_version")
    if app_version is None:
        app_version = "unknown"
    else:
        if not isinstance(app_version, str) or len(app_version) > 32 or not _encodable(app_version):
            fail("invalid_app_version")
        app_version = clean_text(app_version, 32) or "unknown"

    kind = data.get("kind")
    if kind is None:
        kind = "other"
    elif not isinstance(kind, str) or not _encodable(kind) or kind not in KINDS:
        fail("invalid_kind")

    stars = data.get("stars")
    if stars is not None and (isinstance(stars, bool) or not isinstance(stars, int) or not 1 <= stars <= 5):
        fail("invalid_stars")

    tags_raw = data.get("tags")
    if tags_raw is None:
        tags_raw = []
    if not isinstance(tags_raw, list) or len(tags_raw) > MAX_TAGS:
        fail("invalid_tags")
    tags: list[str] = []
    for tag in tags_raw:
        if not isinstance(tag, str) or not _encodable(tag) or len(tag) > 40 or "," in tag:
            fail("invalid_tags")
        cleaned = clean_text(tag, 40)
        if cleaned:
            tags.append(cleaned)
    tags = list(dict.fromkeys(tags))

    note = data.get("note")
    if note is not None:
        if not isinstance(note, str) or len(note) > MAX_NOTE or not _encodable(note):
            fail("invalid_note")
        note = clean_text(note, MAX_NOTE, allow_newlines=True)

    source = data.get("source")
    if source is None:
        source = default_source
    elif not isinstance(source, str) or not _encodable(source) or source not in SOURCES:
        fail("invalid_source")

    row = {
        "idempotency_key": key,
        "app_version": app_version,
        "kind": kind,
        "stars": stars,
        "tags": ",".join(tags),
        "note": note,
        "source": source,
    }
    if row["stars"] is None and row["note"] is None and not row["tags"]:
        fail("empty_feedback")
    return row


def _parse_trusted_proxies(raw: str) -> list:
    nets = []
    for part in raw.split(","):
        part = part.strip()
        if not part:
            continue
        try:
            nets.append(ipaddress.ip_network(part, strict=False))
        except ValueError:
            try:
                nets.append(ipaddress.ip_network(ipaddress.ip_address(part)))
            except ValueError:
                continue
    return nets


TRUSTED_PROXIES = _parse_trusted_proxies(TRUSTED_PROXIES_RAW)


def _is_trusted(ip_str: str) -> bool:
    try:
        addr = ipaddress.ip_address(ip_str)
    except ValueError:
        return False
    return any(addr in net for net in TRUSTED_PROXIES)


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

    def _client_ip(self) -> str:
        peer = self.client_address[0] if self.client_address else "unknown"
        # 只有来自受信反代（本机 / Docker 网桥等）才采信 X-Forwarded-For；
        # 取最右侧不属于受信代理的合法地址（反代追加的真实客户端），避免客户端伪造首个值绕过限流。
        if _is_trusted(peer):
            xff = self.headers.get("X-Forwarded-For") or ""
            candidates = [c.strip() for c in xff.split(",") if c.strip()]
            for ip in reversed(candidates):
                try:
                    ipaddress.ip_address(ip)
                except ValueError:
                    continue
                if not _is_trusted(ip):
                    return ip
            real = (self.headers.get("X-Real-IP") or "").strip()
            if real:
                try:
                    ipaddress.ip_address(real)
                    if not _is_trusted(real):
                        return real
                except ValueError:
                    pass
        return peer

    def _client_key(self) -> str:
        # 不存原始 IP：哈希成短的进程内键，仅用于限流计数，重启即失效。
        return hashlib.sha256(self._client_ip().encode()).hexdigest()[:16]

    def _read_raw_body(self) -> tuple[bytes | None, int | None]:
        """读取原始请求体。返回 (raw, error_code)；error_code 非 None 表示失败。"""
        raw_len = self.headers.get("Content-Length") or "0"
        try:
            length = int(raw_len)
        except ValueError:
            return None, 400
        if length <= 0:
            return None, 400
        if length > MAX_BODY:
            return None, 413
        try:
            raw = self.rfile.read(length)
        except OSError:
            return None, 400
        if len(raw) < length:
            return None, 400
        return raw, None

    @staticmethod
    def _parse_json(raw: bytes) -> dict | None:
        """严格 JSON：拒绝坏 UTF-8、NaN/Infinity、重复键、非对象。"""
        try:
            text = raw.decode("utf-8")
        except UnicodeDecodeError:
            return None

        def _no_duplicate(pairs):
            names = [k for k, _ in pairs]
            if len(names) != len(set(names)):
                raise ValueError("duplicate key")
            return dict(pairs)

        def _reject_constant(name):
            raise ValueError(name)

        try:
            data = json.loads(text, object_pairs_hook=_no_duplicate, parse_constant=_reject_constant)
        except ValueError:
            return None
        return data if isinstance(data, dict) else None

    def _json_body_admin(self) -> dict | None:
        raw, error = self._read_raw_body()
        if error is not None or raw is None:
            return None
        return self._parse_json(raw)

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
        # 只对真正的拒绝响应断开连接（413 未读取请求体，必须断开避免半截流）；
        # 409 幂等命中保持 keep-alive，避免客户端读到半截响应。
        if code in (HTTPStatus.UNAUTHORIZED, HTTPStatus.FORBIDDEN, HTTPStatus.TOO_MANY_REQUESTS,
                    HTTPStatus.REQUEST_ENTITY_TOO_LARGE):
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
            self._send(429, {"ok": False, "saved": False, "error": "rate_limited"}, cors=cors)
            return
        raw, error = self._read_raw_body()
        if error == 413:
            self._send(413, {"ok": False, "saved": False, "error": "payload_too_large"}, cors=cors)
            return
        if error is not None or raw is None:
            self._send(400, {"ok": False, "saved": False, "error": "bad_request"}, cors=cors)
            return
        data = self._parse_json(raw)
        if data is None:
            self._send(400, {"ok": False, "saved": False, "error": "bad_request"}, cors=cors)
            return
        if source_override:
            data["source"] = source_override
        default_source = source_override if source_override in SOURCES else "app-manual"
        # 幂等键可由请求头 Idempotency-Key 兜底；同时给出且不一致时拒绝，不猜测。
        header_key = (self.headers.get("Idempotency-Key") or "").strip()
        body_key = data.get("idempotency_key")
        if isinstance(body_key, str) and body_key.strip() and header_key and body_key.strip() != header_key:
            self._send(422, {"ok": False, "saved": False, "error": "idempotency_key_mismatch"}, cors=cors)
            return
        if not (isinstance(body_key, str) and body_key.strip()) and header_key:
            data["idempotency_key"] = header_key
        try:
            row = validate_row(data, default_source)
        except InvalidField as ex:
            self._send(422, {"ok": False, "saved": False, "error": ex.error}, cors=cors)
            return
        key = row["idempotency_key"]
        # 回执绑定本次传输的精确字节：客户端可自行哈希比对，确认服务端确认的就是这条请求。
        raw_hash = hashlib.sha256(raw).hexdigest()
        try:
            with db() as conn:
                conn.execute(
                    "INSERT INTO feedback (created_at, idempotency_key, app_version, kind, stars, tags, note, source, content_hash, content_hash_version)"
                    " VALUES (datetime('now'), ?, ?, ?, ?, ?, ?, ?, ?, 1)",
                    (key, row["app_version"], row["kind"], row["stars"], row["tags"], row["note"], row["source"], raw_hash),
                )
            self._send(201, {"ok": True, "saved": True, "duplicate": False, "idempotency_key": key,
                             "content_hash": raw_hash}, cors=cors)
        except sqlite3.IntegrityError:
            with db() as conn:
                existing = conn.execute("SELECT * FROM feedback WHERE idempotency_key = ?", (key,)).fetchone()
            if existing is None:
                self._send(500, {"ok": False, "saved": False, "error": "storage"}, cors=cors)
                return
            stored = dict(existing)
            stored_version = stored.get("content_hash_version") or 0
            stored_hash = stored.get("content_hash") or ""
            confirmed = (stored_version == 1
                         and bool(stored_hash)
                         and hmac.compare_digest(stored_hash, raw_hash)
                         and (source_override is None or source_override == stored.get("source")))
            if confirmed:
                # 仅当幂等键对应内容与本次传输逐字节一致时，重放才视为「已收且已保存」。
                self._send(409, {"ok": True, "saved": True, "duplicate": True, "idempotency_key": key,
                                 "content_hash": stored_hash}, cors=cors)
            else:
                self._send(409, {"ok": False, "saved": False, "duplicate": False, "error": "idempotency_conflict",
                                 "idempotency_key": key}, cors=cors)
        except sqlite3.Error:
            self._send(500, {"ok": False, "saved": False, "error": "storage"}, cors=cors)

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
        loved_freq: dict[str, int] = {}
        problem_freq: dict[str, int] = {}
        usage_freq: dict[str, int] = {}
        for r in tag_counts:
            for t in (r["tags"] or "").split(","):
                if not t:
                    continue
                if t.startswith("状态："):
                    usage_freq[t[3:]] = usage_freq.get(t[3:], 0) + 1
                elif t.startswith("喜欢："):
                    loved_freq[t[3:]] = loved_freq.get(t[3:], 0) + 1
                elif t.startswith("问题："):
                    problem_freq[t[3:]] = problem_freq.get(t[3:], 0) + 1
                else:
                    tag_freq[t] = tag_freq.get(t, 0) + 1
        # 应用内标签（无前缀）视为问题/体验标签；使用状态与「最喜欢功能」不混入问题排行。
        for t, c in tag_freq.items():
            problem_freq[t] = problem_freq.get(t, 0) + c
        top_problems = sorted(problem_freq.items(), key=lambda kv: (-kv[1], kv[0]))[:10]
        top_loved = sorted(loved_freq.items(), key=lambda kv: (-kv[1], kv[0]))[:10]
        usage_dist = dict(sorted(usage_freq.items(), key=lambda kv: (-kv[1], kv[0])))
        self._send(200, {
            "total": total,
            "last7days": d7,
            "last30days": d30,
            "ratedCount": rated["c"] or 0,
            "ratingCount": rated["c"] or 0,
            "averageStars": round(rated["a"], 2) if rated["a"] is not None else None,
            "starDistribution": {str(r["stars"]): r["c"] for r in dist},
            "byVersion": {r["app_version"]: r["c"] for r in by_version},
            "byKind": {r["kind"]: r["c"] for r in by_kind},
            "topTags": [{"tag": t, "count": c} for t, c in top_problems],
            "topProblems": [{"tag": t, "count": c} for t, c in top_problems],
            "topLoved": [{"tag": t, "count": c} for t, c in top_loved],
            "usageDistribution": usage_dist,
            "ratingCountNote": "匿名反馈不收集用户身份，无法按人去重统计人数；仅统计评分条数。",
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
        if not -(2 ** 63) <= fid < 2 ** 63:
            self._send(400, {"error": "bad_id"})
            return
        data = self._json_body_admin()
        if data is None:
            self._send(400, {"error": "bad_request"})
            return
        sets, args = [], []
        if "status" in data:
            status = data["status"]
            if not isinstance(status, str) or status not in STATUSES:
                self._send(422, {"error": "invalid_status"})
                return
            sets.append("status = ?"); args.append(status)
        if "adminNote" in data:
            admin_note = data["adminNote"]
            if not isinstance(admin_note, str) or not _encodable(admin_note) or len(admin_note) > 500:
                self._send(422, {"error": "invalid_admin_note"})
                return
            sets.append("admin_note = ?"); args.append(clean_text(admin_note, 500, allow_newlines=True) or "")
        if "linkedVersion" in data:
            linked = data["linkedVersion"]
            if not isinstance(linked, str) or not _encodable(linked) or len(linked) > 32:
                self._send(422, {"error": "invalid_linked_version"})
                return
            sets.append("linked_version = ?"); args.append(clean_text(linked, 32) or "")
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
