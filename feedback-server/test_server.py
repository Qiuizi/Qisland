#!/usr/bin/env python3
"""feedback 服务端自动化测试：正常、异常、空输入、超长输入、幂等、限流、权限隔离、持久化、CSV 注入防护。
运行：python3 test_server.py   全部通过输出 SERVER_TESTS_OK，有失败退出码 1。
"""
import hashlib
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
    data = body if isinstance(body, bytes) else json.dumps(body, ensure_ascii=False).encode() if body is not None else None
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
    evidence_dir = ROOT.parent / ".local" / "acceptance" / "5.5.0" / "rework"
    evidence_dir.mkdir(parents=True, exist_ok=True)
    tmp = tempfile.mkdtemp(prefix="fbtest-", dir=evidence_dir)
    dbpath = os.path.join(tmp, "feedback.db")
    env = dict(os.environ, FEEDBACK_DB=dbpath, FEEDBACK_ADMIN_KEY=ADMIN_KEY, FEEDBACK_PORT=str(PORT),
               FEEDBACK_RATE_LIMIT="100", FEEDBACK_TRUSTED_PROXIES="")
    proc = subprocess.Popen([sys.executable, str(ROOT / "server.py")], env=env,
                            stdout=subprocess.DEVNULL, stderr=open(os.path.join(tmp, "server-stderr.log"), "w"))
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
        k1 = {"idempotency_key": "k1", "app_version": "5.5.0", "kind": "rating",
              "stars": 5, "tags": ["内存占用"], "note": "很好用", "source": "app-invite"}
        k1_raw = json.dumps(k1, ensure_ascii=False).encode("utf-8")
        k1_hash = hashlib.sha256(k1_raw).hexdigest()
        code, body = req("POST", "/v1/feedback", k1_raw)
        check(code == 201 and body == {"ok": True, "saved": True, "duplicate": False,
              "idempotency_key": "k1", "content_hash": k1_hash},
              "normal submit 201 with exact POST-byte receipt")

        # 幂等：同 key 同内容重放 → 409 duplicate + saved；同 key 改内容 → 409 conflict not saved
        code, body = req("POST", "/v1/feedback", {
            "idempotency_key": "k1", "app_version": "5.5.0", "kind": "rating",
            "stars": 5, "tags": ["内存占用"], "note": "很好用", "source": "app-invite"})
        check(code == 409 and body == {"ok": True, "saved": True, "duplicate": True,
              "idempotency_key": "k1", "content_hash": k1_hash}, "exact replay receipt")
        for other in (k1_raw + b" ", json.dumps(k1, ensure_ascii=True).encode()):
            code, body = req("POST", "/v1/feedback", other)
            check(code == 409 and body.get("saved") is False and body.get("error") == "idempotency_conflict",
                  "same JSON semantics but different bytes conflicts")
        code, body = req("POST", "/v1/feedback/web", k1_raw)
        check(code == 409 and body.get("saved") is False, "cross endpoint source change conflicts")
        code, body = req("POST", "/v1/feedback", {
            "idempotency_key": "k1", "app_version": "5.5.0", "kind": "rating", "stars": 1})
        check(code == 409 and body.get("ok") is False and body.get("saved") is False
              and body.get("error") == "idempotency_conflict", "idempotency conflict different content 409")
        code, body = req("GET", "/admin/list?q=很好用", headers={"Authorization": "Bearer " + ADMIN_KEY})
        check(body["total"] == 1 and body["items"][0]["stars"] == 5, "conflict did not alter stored row")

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

        # 无效类型、长度、幂等键不允许隐式转换、截断或吞掉字段。
        for fields in ({"note": "长" * 1001}, {"tags": ["x"] * 33}, {"tags": ["x" * 41]},
                       {"app_version": "a" * 33}, {"idempotency_key": "k" * 65}, {"idempotency_key": " key "},
                       {"kind": []}, {"source": {}}, {"stars": True}, {"stars": 99}, {"stars": "5"},
                       {"tags": {}}, {"tags": [3]}, {"tags": ["a,b"]}, {"note": []},
                       {"note": "\ud800"}, {"idempotency_key": 3}):
            invalid = {"idempotency_key": "invalid", "kind": "suggestion", "note": "x", **fields}
            code, body = req("POST", "/v1/feedback", json.dumps(invalid).encode())
            check(code == 422 and body.get("saved") is False, "reject invalid field " + repr(fields)[:100])
        for malformed in (b'{"note":"\xff"}', b'{', b'[]', b'{"note":NaN}', b'{"note":"x","note":"y"}'):
            code, body = req("POST", "/v1/feedback", malformed)
            check(code == 400 and body.get("saved") is False, "malformed JSON/UTF8 rejected")
        code, body = req("POST", "/v1/feedback", b" " * 8193)
        check(code == 413 and body.get("saved") is False, "oversized body 413")
        code, body = req("POST", "/v1/feedback", {"idempotency_key": "body-key", "note": "x"},
                         {"Idempotency-Key": "header-key"})
        check(code == 422 and body.get("saved") is False, "conflicting body/header key rejected")
        code, body = req("POST", "/v1/feedback", {"idempotency_key": "collision", "tags": ["a", "b"]})
        check(code == 201, "two tags stored")
        code, body = req("POST", "/v1/feedback", {"idempotency_key": "collision", "tags": ["a,b"]})
        check(code in (409, 422) and body.get("saved") is False, "comma separator collision not confirmed")

        # web 来源固定
        code, _ = req("POST", "/v1/feedback/web", {"idempotency_key": "k8", "kind": "suggestion", "note": "网页提交", "source": "app-invite"})
        check(code == 201, "web submit ok")
        code, body = req("GET", "/admin/list?q=网页提交", headers={"Authorization": "Bearer " + ADMIN_KEY})
        check(body["items"][0]["source"] == "web", "web source enforced")

        # 应用内未带 source 不默认成 web（应为 app-manual）；questionnaire 多标签不截断
        code, _ = req("POST", "/v1/feedback", {"idempotency_key": "src-default", "kind": "other", "note": "无来源标注"})
        check(code == 201, "missing source accepted")
        code, body = req("GET", "/admin/list?q=无来源标注", headers={"Authorization": "Bearer " + ADMIN_KEY})
        check(body["items"][0]["source"] == "app-manual", "missing source defaults to app-manual, not web")
        many_tags = [f"标签{i}" for i in range(12)]
        code, _ = req("POST", "/v1/feedback/web", {
            "idempotency_key": "tags-12", "kind": "rating", "stars": 4,
            "tags": ["状态：已停用", "喜欢：剪贴板", "问题：内存占用"] + many_tags,
            "note": "标签排行测试", "source": "web"})
        check(code == 201, "more than 8 tags accepted")
        code, body = req("GET", "/admin/list?q=标签排行测试", headers={"Authorization": "Bearer " + ADMIN_KEY})
        stored_tags = body["items"][0]["tags"].split(",") if body["items"] else []
        check(len(stored_tags) == 15, f"all 15 survey/app tags stored (got {len(stored_tags)})")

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
        check(stats.get("ratingCount") == stats.get("ratedCount") and "ratingCountNote" in stats,
              "stats distinguishes anonymous rating count")
        check(stats.get("ratingCount") == 3 and abs((stats.get("averageStars") or 0) - 4.0) < 1e-9
              and stats.get("starDistribution") == {"3": 1, "4": 1, "5": 1},
              f"stars=null feedback excluded from rating count/average/distribution: {stats.get('ratingCount')}/{stats.get('averageStars')}/{stats.get('starDistribution')}")
        code, body = req("GET", "/admin/list?q=希望支持中文排序", headers={"Authorization": "Bearer " + ADMIN_KEY})
        check(code == 200 and body["total"] == 1 and body["items"][0]["stars"] is None,
              "pure suggestion stored without stars and excluded from average")
        problem_names = [x["tag"] for x in stats.get("topProblems", [])]
        loved_names = [x["tag"] for x in stats.get("topLoved", [])]
        check("已停用" not in problem_names and "剪贴板" not in problem_names
              and all(not n.startswith(("状态：", "喜欢：")) for n in problem_names),
              "problem ranking excludes usage status and loved features")
        check("内存占用" in problem_names and "剪贴板" in loved_names
              and stats.get("usageDistribution", {}).get("已停用") == 1,
              "stats separates problems, loved features and usage distribution")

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
        for patch in ({"status": []}, {"status": {}}, {"adminNote": []}, {"linkedVersion": "x" * 33}):
            code, _ = req("PATCH", "/admin/status?id=1", patch, {"Authorization": "Bearer " + ADMIN_KEY})
            check(code == 422, "invalid patch rejected " + repr(patch))
        code, _ = req("PATCH", "/admin/status?id=999999999999999999999", {"status": "resolved"}, {"Authorization": "Bearer " + ADMIN_KEY})
        check(code == 400, "out-of-range DB row id rejected")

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
                      FEEDBACK_PORT=str(PORT + 1), FEEDBACK_RATE_LIMIT="5", FEEDBACK_TRUSTED_PROXIES="")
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

        # 反代限流：受信代理解析 X-Forwarded-For，不同用户独立限流；非受信来源伪造 XFF 无效
        def spawn_rl(port, extra_env, dbname):
            e = dict(os.environ, FEEDBACK_DB=os.path.join(tmp, dbname), FEEDBACK_ADMIN_KEY=ADMIN_KEY,
                     FEEDBACK_PORT=str(port), FEEDBACK_RATE_LIMIT="5")
            e.update(extra_env)
            p = _sp.Popen([sys.executable, str(ROOT / "server.py")], env=e,
                          stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            for _ in range(40):
                try:
                    with urllib.request.urlopen(urllib.request.Request(f"http://127.0.0.1:{port}/v1/health"), timeout=2) as _r:
                        if _r.status == 200:
                            break
                except (ConnectionError, OSError):
                    pass
                time.sleep(0.15)
            return p

        def post_with_xff(port, idx, xff):
            rr = urllib.request.Request(f"http://127.0.0.1:{port}/v1/feedback", method="POST")
            rr.add_header("Content-Type", "application/json")
            rr.add_header("X-Forwarded-For", xff)
            d = json.dumps({"idempotency_key": f"px-{port}-{idx}", "kind": "other", "note": "proxy" + str(idx)}).encode()
            try:
                with urllib.request.urlopen(rr, data=d, timeout=5) as _r:
                    return _r.status
            except urllib.error.HTTPError as e:
                e.read()
                return e.code

        proxy_trusted = spawn_rl(PORT + 2, {"FEEDBACK_TRUSTED_PROXIES": "127.0.0.1,::1"}, "proxy-trusted.db")
        try:
            # 不同客户端 IP 各自 5 次限额：6 个不同用户各发 1 次 + 每人最多 5 次，不共享全站限额
            codes = [post_with_xff(PORT + 2, i, f"203.0.113.{i}") for i in range(1, 7)]
            check(all(c == 201 for c in codes), f"reverse proxy per-client buckets (got {codes})")
            for k in range(4):
                check(post_with_xff(PORT + 2, 100 + k, "203.0.113.1") == 201, "same proxy client up to 5 allowed")
            check(post_with_xff(PORT + 2, 200, "203.0.113.1") == 429, "same proxy client 6th request limited")
            # 客户端伪造首个 XFF，反代追加真实 IP 在最右：应按最右非受信地址计桶
            check(post_with_xff(PORT + 2, 300, "198.51.100.77, 203.0.113.1") == 429,
                  "spoofed left XFF ignored in favor of proxy-appended rightmost client IP")
        finally:
            proxy_trusted.terminate()
            proxy_trusted.wait(timeout=5)

        proxy_untrusted = spawn_rl(PORT + 3, {}, "proxy-untrusted.db")
        try:
            codes = [post_with_xff(PORT + 3, i, f"203.0.113.{i}") for i in range(1, 8)]
            check(codes == [201] * 5 + [429] * 2,
                  f"untrusted peer XFF ignored (shared peer bucket, got {codes})")
        finally:
            proxy_untrusted.terminate()
            proxy_untrusted.wait(timeout=5)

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
        # Simulate a row with only the legacy canonical hash (no raw-byte proof).
        with sqlite3.connect(restored_db) as c:
            cols = {r[1] for r in c.execute("PRAGMA table_info(feedback)")}
            if "content_hash_version" in cols:
                c.execute("UPDATE feedback SET content_hash_version=0 WHERE idempotency_key='k2'")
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

            code, body = req("POST", "/v1/feedback", k1_raw)
            check(code == 409 and body.get("saved") is True and body.get("content_hash") == k1_hash,
                  "raw-byte receipt survives backup/restore")
            code, body = req("POST", "/v1/feedback", {"idempotency_key": "k2", "kind": "rating", "stars": 3,
                             "source": "app-manual", "app_version": "5.5.0"})
            check(code == 409 and body.get("saved") is False, "legacy row cannot confirm unverifiable replay")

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

        # 部署文件与源码一致性：image/ 下的容器构建副本必须与顶层源码逐字节一致
        check((ROOT / "server.py").read_bytes() == (ROOT / "image" / "server.py").read_bytes(),
              "image/server.py matches feedback-server/server.py")
        check((ROOT / "admin.html").read_bytes() == (ROOT / "image" / "admin.html").read_bytes(),
              "image/admin.html matches feedback-server/admin.html")
        compose_txt = (ROOT / "compose.yaml").read_text(encoding="utf-8")
        check("FEEDBACK_HOST" in compose_txt and "FEEDBACK_ADMIN_KEY" in compose_txt
              and "127.0.0.1:" in compose_txt and "FEEDBACK_TRUSTED_PROXIES" in compose_txt,
              "compose.yaml exposes required env and loopback-only port binding")

    finally:
        if proc.poll() is None:
            proc.terminate()
            proc.wait(timeout=5)

    print(f"evidence={tmp}")
    print(f"passed={passed} failed={failed}")
    if failed:
        sys.exit(1)
    print("SERVER_TESTS_OK")


if __name__ == "__main__":
    main()
