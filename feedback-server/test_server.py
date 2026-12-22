#!/usr/bin/env python3
"""feedback 服务端自动化测试：正常、异常、空输入、超长输入、幂等、限流、权限隔离、持久化、CSV 注入防护。
运行：python3 test_server.py   全部通过输出 SERVER_TESTS_OK，有失败退出码 1。
"""
import json
import os
import subprocess
import sys
import tempfile
import time
import urllib.request
import urllib.error
from pathlib import Path

ROOT = Path(__file__).parent
PORT = 18973
BASE = f"http://127.0.0.1:{PORT}"
ADMIN_KEY = "test-admin-key-000"

passed = 0
failed = 0


def check(cond, name):
    global passed, failed
    if cond:
        passed += 1
    else:
        failed += 1
        print(f"FAIL  {name}")


def req(method, path, body=None, headers=None):
    from urllib.parse import quote
    r = urllib.request.Request(BASE + quote(path, safe="/?&=%"), method=method)
    if body is not None:
        r.add_header("Content-Type", "application/json")
    for k, v in (headers or {}).items():
        r.add_header(k, v)
    data = json.dumps(body, ensure_ascii=False).encode() if body is not None else None
    try:
        with urllib.request.urlopen(r, data=data, timeout=5) as resp:
            return resp.status, json.loads(resp.read().decode() or "{}")
    except urllib.error.HTTPError as e:
        raw = e.read().decode()
        try:
            return e.code, json.loads(raw or "{}")
        except json.JSONDecodeError:
            return e.code, {"raw": raw}


def req_csv(method, path, headers=None):
    r = urllib.request.Request(BASE + path, method=method)
    for k, v in (headers or {}).items():
        r.add_header(k, v)
    try:
        with urllib.request.urlopen(r, timeout=5) as resp:
            return resp.status, resp.read().decode("utf-8-sig")
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode()


def main():
    tmp = tempfile.mkdtemp(prefix="fbtest-")
    dbpath = os.path.join(tmp, "feedback.db")
    env = dict(os.environ, FEEDBACK_DB=dbpath, FEEDBACK_ADMIN_KEY=ADMIN_KEY, FEEDBACK_PORT=str(PORT),
               FEEDBACK_RATE_LIMIT="100")
    proc = subprocess.Popen([sys.executable, str(ROOT / "server.py")], env=env,
                            stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
    try:
        for _ in range(30):
            try:
                code, body = req("GET", "/v1/health")
                if code == 200 and body.get("ok"):
                    break
            except (ConnectionError, OSError):
                pass
            time.sleep(0.2)
        else:
            raise SystemExit("server did not start")

        # 健康检查
        code, body = req("GET", "/v1/health")
        check(code == 200 and body["ok"] is True, "health ok")

        # 正常提交（客户端来源）
        code, body = req("POST", "/v1/feedback", {
            "idempotency_key": "k1", "app_version": "5.5.0", "kind": "rating",
            "stars": 5, "tags": ["内存占用"], "note": "很好用", "source": "app-invite"})
        check(code == 201 and body["ok"], "normal submit 201")

        # 幂等：同 key 再提交 → 409 duplicate
        code, body = req("POST", "/v1/feedback", {
            "idempotency_key": "k1", "app_version": "5.5.0", "kind": "rating", "stars": 1})
        check(code == 409 and body.get("duplicate") is True, "idempotency 409")

        # 只评分 / 只建议 / 只有标签，都可以
        code, _ = req("POST", "/v1/feedback", {"idempotency_key": "k2", "kind": "rating", "stars": 3, "source": "app-manual", "app_version": "5.5.0"})
        check(code == 201, "stars only accepted")
        code, _ = req("POST", "/v1/feedback", {"idempotency_key": "k3", "kind": "suggestion", "note": "希望支持中文排序", "source": "app-manual", "app_version": "5.5.0"})
        check(code == 201, "note only accepted")
        code, _ = req("POST", "/v1/feedback", {"idempotency_key": "k4", "kind": "bug", "tags": ["自动更新"], "source": "app-manual", "app_version": "5.5.0"})
        check(code == 201, "tags only accepted")

        # 空输入：星级/正文/标签全空 → 422
        code, _ = req("POST", "/v1/feedback", {"idempotency_key": "k5", "kind": "other"})
        check(code == 422, "empty feedback 422")

        # 非法 JSON / 空 body
        code, _ = req("POST", "/v1/feedback", None)
        check(code == 400, "missing body 400")

        # 超长正文截断到 1000（2000 字 × 3 字节 = 6000 字节，在 8KB 请求上限内）
        code, _ = req("POST", "/v1/feedback", {
            "idempotency_key": "k6", "kind": "suggestion", "note": "长" * 2000})
        check(code == 201, "oversized note truncated accepted")
        code, body = req("GET", "/admin/list?q=长长长", headers={"Authorization": "Bearer " + ADMIN_KEY})
        note = body["items"][0]["note"] if body.get("items") else ""
        check(len(note) == 1000, f"note clamped to 1000 (got {len(note)})")

        # 非法星级钳位
        code, _ = req("POST", "/v1/feedback", {"idempotency_key": "k7", "kind": "rating", "stars": 99, "note": "x"})
        check(code == 201, "bad stars clamped not rejected")
        code, body = req("GET", "/admin/list?q=x", headers={"Authorization": "Bearer " + ADMIN_KEY})
        check(body["items"][0]["stars"] is None, "bad stars nulled")

        # web 来源固定
        code, _ = req("POST", "/v1/feedback/web", {"idempotency_key": "k8", "kind": "suggestion", "note": "网页提交", "source": "app-invite"})
        check(code == 201, "web submit ok")
        code, body = req("GET", "/admin/list?q=网页提交", headers={"Authorization": "Bearer " + ADMIN_KEY})
        check(body["items"][0]["source"] == "web", "web source enforced")

        # 管理端未带凭据 → 401
        code, _ = req("GET", "/admin/stats")
        check(code == 401, "admin requires auth (stats)")
        code, _ = req("GET", "/admin/list")
        check(code == 401, "admin requires auth (list)")
        code, _ = req("PATCH", "/admin/status?id=1", {"status": "resolved"})
        check(code == 401, "admin requires auth (patch)")
        code, _ = req("GET", "/admin/export")
        check(code == 401, "admin requires auth (export)")

        # 错误凭据 → 401
        code, _ = req("GET", "/admin/stats", headers={"Authorization": "Bearer wrong-key"})
        check(code == 401, "admin wrong key 401")

        # 管理端带凭据 → 200
        code, stats = req("GET", "/admin/stats", headers={"Authorization": "Bearer " + ADMIN_KEY})
        check(code == 200 and stats["total"] >= 7, "admin stats ok")
        check("averageStars" in stats and "starDistribution" in stats, "stats fields")

        # 分页 / 条件筛选
        code, body = req("GET", "/admin/list?page=1&perPage=2", headers={"Authorization": "Bearer " + ADMIN_KEY})
        check(code == 200 and len(body["items"]) == 2 and body["total"] >= 7, "pagination")
        code, body = req("GET", "/admin/list?kind=suggestion", headers={"Authorization": "Bearer " + ADMIN_KEY})
        check(all(i["kind"] == "suggestion" for i in body["items"]) and body["items"], "kind filter")
        code, body = req("GET", "/admin/list?version=5.5.0", headers={"Authorization": "Bearer " + ADMIN_KEY})
        check(body["total"] == 4 and all(i["app_version"] == "5.5.0" for i in body["items"]), "version filter")

        # 状态修改 + 备注 + 关联版本
        code, _ = req("PATCH", "/admin/status?id=1", body={"status": "planned", "adminNote": "排期 5.6", "linkedVersion": "5.6.0"},
                      headers={"Authorization": "Bearer " + ADMIN_KEY})
        check(code == 200, "admin patch ok")
        code, body = req("GET", "/admin/list", headers={"Authorization": "Bearer " + ADMIN_KEY})
        row = next(i for i in body["items"] if i["id"] == 1)
        check(row["status"] == "planned" and row["admin_note"] == "排期 5.6" and row["linked_version"] == "5.6.0",
              "patch applied")
        code, _ = req("PATCH", "/admin/status?id=1", {"status": "bogus"}, {"Authorization": "Bearer " + ADMIN_KEY})
        check(code == 422, "invalid status rejected")
        code, _ = req("PATCH", "/admin/status?id=1", {"status": "bogus", "adminNote": "should-not-apply"}, {"Authorization": "Bearer " + ADMIN_KEY})
        check(code == 422, "invalid status with note still rejected")
        code, _ = req("PATCH", "/admin/status?id=99999", {"status": "resolved"}, {"Authorization": "Bearer " + ADMIN_KEY})
        check(code == 404, "patch missing id 404")

        # CSV 导出 + 公式注入防护
        code, _ = req("POST", "/v1/feedback", {
            "idempotency_key": "k9", "kind": "suggestion", "note": "=cmd|' /C calc'!A0", "source": "app-manual"})
        check(code == 201, "csv injection sample stored")
        code, csvtext = req_csv("GET", "/admin/export", headers={"Authorization": "Bearer " + ADMIN_KEY})
        check(code == 200 and csvtext.startswith("id,created_at"), "csv export ok")
        check("'=cmd" in csvtext, "csv formula escaped")

        # 限流：独立实例（默认限 5 条/分钟），连发 6 条后第 6 条 → 429
        import subprocess as _sp
        rl_db = os.path.join(tmp, "rl.db")
        rl_env = dict(os.environ, FEEDBACK_DB=rl_db, FEEDBACK_ADMIN_KEY=ADMIN_KEY,
                      FEEDBACK_PORT=str(PORT + 1))
        rl = _sp.Popen([sys.executable, str(ROOT / "server.py")], env=rl_env,
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            base2 = f"http://127.0.0.1:{PORT + 1}"
            for _ in range(40):
                try:
                    with urllib.request.urlopen(urllib.request.Request(base2 + "/v1/health"), timeout=2) as _r:
                        if _r.status == 200:
                            break
                except (ConnectionError, OSError):
                    pass
                time.sleep(0.2)
            limited = 0
            for i in range(7):
                rr = urllib.request.Request(base2 + "/v1/feedback", method="POST")
                rr.add_header("Content-Type", "application/json")
                d = json.dumps({"idempotency_key": f"rl{i}", "kind": "other", "note": f"n{i}"}, ensure_ascii=False).encode()
                try:
                    with urllib.request.urlopen(rr, data=d, timeout=5) as _r:
                        pass
                except urllib.error.HTTPError as e:
                    if e.code == 429:
                        limited += 1
                    e.read()
            check(limited >= 1, "rate limit 429 on 6th submit/minute")
        finally:
            rl.terminate()
            rl.wait(timeout=5)

        # 持久化：重启后数据还在 + 备份可实际恢复
        proc.terminate()
        proc.wait(timeout=5)
        import shutil
        import sqlite3
        backup_db = os.path.join(tmp, "feedback-backup.db")
        src_conn = sqlite3.connect(dbpath)
        dst_conn = sqlite3.connect(backup_db)
        src_conn.backup(dst_conn)
        dst_conn.close()
        src_conn.close()
        restored_db = os.path.join(tmp, "feedback-restored.db")
        shutil.copy2(backup_db, restored_db)
        env_restored = dict(env, FEEDBACK_DB=restored_db)
        proc2 = subprocess.Popen([sys.executable, str(ROOT / "server.py")], env=env_restored,
                                 stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            for _ in range(30):
                try:
                    code, body = req("GET", "/v1/health")
                    if code == 200 and body.get("ok"):
                        break
                except (ConnectionError, OSError):
                    pass
                time.sleep(0.2)
            code, body = req("GET", "/admin/list", headers={"Authorization": "Bearer " + ADMIN_KEY})
            check(code == 200 and body["total"] >= 7, "data survives restart and backup restore")
            code, body = req("GET", "/admin/list?q=排期", headers={"Authorization": "Bearer " + ADMIN_KEY})
            check(body["total"] == 1 and body["items"][0]["id"] == 1, "admin note survives restart and backup restore")

            # 新增安全回归：空幂等键 422、非法分页 400、OPTIONS CORS、CSV \t 注入、管理页安全头
            code, _ = req("POST", "/v1/feedback", {"idempotency_key": "", "kind": "suggestion", "note": "no key"})
            check(code == 422, "empty idempotency key rejected with 422")
            code, _ = req("GET", "/admin/list?page=abc", headers={"Authorization": "Bearer " + ADMIN_KEY})
            check(code == 400, "non-numeric page rejected with 400")
            opt_req = urllib.request.Request(BASE + "/v1/feedback/web", method="OPTIONS")
            opt_req.add_header("Origin", "https://qiuizi.github.io")
            opt_req.add_header("Access-Control-Request-Method", "POST")
            with urllib.request.urlopen(opt_req, timeout=5) as opt_resp:
                check(opt_resp.status == 204 and opt_resp.headers.get("Access-Control-Allow-Origin") == "https://qiuizi.github.io",
                      "CORS preflight allows official site origin")
            adm_req = urllib.request.Request(BASE + "/admin", method="GET")
            with urllib.request.urlopen(adm_req, timeout=5) as adm_resp:
                html_text = adm_resp.read().decode("utf-8")
                check(adm_resp.status == 200 and "Content-Security-Policy" in adm_resp.headers
                      and adm_resp.headers.get("X-Frame-Options") == "DENY"
                      and "escapeHtml(String(t.tag))" in html_text,
                      "admin page sends CSP/X-Frame-Options and escapes tags")
            code, _ = req("POST", "/v1/feedback", {
                "idempotency_key": "csv-tab-1", "kind": "suggestion", "note": "\t=1+1", "source": "app-manual"})
            check(code == 201, "tab-prefixed formula sample stored")
            code, csvtext = req_csv("GET", "/admin/export", headers={"Authorization": "Bearer " + ADMIN_KEY})
            check(code == 200 and "'=1+1" in csvtext and ",\t=1+1" not in csvtext, "csv escapes tab-prefixed formula end-to-end")
            sys.path.insert(0, str(ROOT))
            import server as _srv
            check(_srv.csv_cell("\t=1+1") == "'\t=1+1"
                  and _srv.csv_cell("  +1") == "'  +1"
                  and _srv.csv_cell("\r@cmd") == "\"'\r@cmd\"",
                  "csv_cell escapes tab, leading-space, and CR formulas")
        finally:
            proc2.terminate()
            proc2.wait(timeout=5)

    finally:
        if proc.poll() is None:
            proc.terminate()
            proc.wait(timeout=5)

    print(f"passed={passed} failed={failed}")
    if failed:
        sys.exit(1)
    print("SERVER_TESTS_OK")


if __name__ == "__main__":
    main()
