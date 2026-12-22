# feedback-server

Qisland 用户反馈服务：单文件 Python（仅标准库）+ SQLite + 管理页。

## 本地运行

```bash
FEEDBACK_DB=./feedback.db FEEDBACK_ADMIN_KEY=<密钥> python3 server.py
# 健康检查
curl http://127.0.0.1:8080/v1/health
# 管理页
open http://127.0.0.1:8080/admin
```

## 测试

```bash
python3 test_server.py      # 62 项检查，全部通过输出 SERVER_TESTS_OK
```

## 接口

| 方法 | 路径 | 鉴权 | 说明 |
|---|---|---|---|
| GET | /v1/health | 无 | 健康检查（含 DB 连通） |
| POST | /v1/feedback | 无 | 软件内反馈提交（限 5 条/IP/分钟，8KB 上限，Idempotency-Key 去重） |
| POST | /v1/feedback/web | 无 | 官网问卷提交（来源强制 web） |
| GET | /admin | 无（静态页） | 管理页 HTML（数据接口仍需密钥） |
| GET | /admin/stats | Bearer | 统计：总量、7/30 天、评分条数、平均分、星级分布、版本对比、问题/喜爱/使用状态分组统计 |
| GET | /admin/list | Bearer | 分页/筛选（status/kind/version/q） |
| PATCH | /admin/status?id=N | Bearer | 改状态/内部备注/关联版本 |
| GET | /admin/export | Bearer | CSV 导出（防公式注入） |

提交字段（全部最小化收集，不含 IP / 设备标识 / 用户路径）：
`idempotency_key, app_version, kind(rating|suggestion|bug|performance|ui|plugin|other), stars(1-5 可空), tags(≤32×40 字符), note(≤1000 字符 可空), source(app-invite|app-manual|web|survey)`

回执约定（客户端/网页均严格校验，不把 200/409 直接当成功）：
- 新建成功 `201 {"ok":true,"saved":true,"duplicate":false,"idempotency_key":"...","content_hash":"..."}`
- 同键同内容重放 `409 {"ok":true,"saved":true,"duplicate":true,"idempotency_key":"...","content_hash":"..."}`
- 同键不同内容冲突 `409 {"ok":false,"saved":false,"duplicate":false,"error":"idempotency_conflict","idempotency_key":"..."}`
- 校验失败 `422` / 超限 `413` / 限流 `429` / 服务异常 `500` 均为明确非成功响应。

环境变量：
- `FEEDBACK_DB`（默认 `/data/feedback.db`）
- `FEEDBACK_ADMIN_KEY`（必填；为空时管理接口全部 401）
- `FEEDBACK_HOST`（默认 `127.0.0.1`；容器内默认 `0.0.0.0`）
- `FEEDBACK_PORT`（默认 `8080`）
- `FEEDBACK_RATE_LIMIT`（每客户端每分钟提交上限，默认 `5`）
- `FEEDBACK_CORS_ORIGINS`（默认 `https://qiuizi.github.io`）
- `FEEDBACK_TRUSTED_PROXIES`（默认 `127.0.0.1,::1,172.16.0.0/12,10.0.0.0/8`）：仅当直连来源属于受信反代时采信 `X-Forwarded-For`/`X-Real-IP`，并取最右侧非受信地址作为限流桶，避免反代后所有用户共享全站每分钟 5 次限额，也不信任客户端伪造的左侧条目。

日志只记行为不记内容：访问不落日志；异常经 `logging driver local`（5MB×3）。

## 服务器部署（aliyun，devkit 约定）

```bash
ssh aliyun
cd /srv/dev && bash kit/project.sh new feedback
cd projects/feedback
# 把 feedback-server/ 的 compose.yaml、image/、test_server.py 拷到该目录（scp 或粘贴）
mkdir -p image data && cp <源>/image/{Dockerfile,server.py,admin.html} image/
cp <源>/compose.yaml .
echo "HOST_PORT=18766" >> .env
echo "FEEDBACK_ADMIN_KEY=<生成一个长随机密钥>" >> .env   # openssl rand -hex 32
sudo docker compose build
sudo docker compose up -d
sudo docker compose ps
curl -s http://127.0.0.1:18766/v1/health
```

数据备份沿用 devkit：`bash /srv/dev/kit/project.sh backup feedback`（先 `docker compose stop`）。

公网入口：当前 443 被 info-brief（info-station）占用。若需公网 HTTPS 暴露，需要新增反代或换端口，
属于生产变更，需单独授权后再做。客户端与官网默认端点保持为空（未配置时不发出任何请求），
上线时再配置 DNS + 反代，并通过环境变量 `QISLAND_FEEDBACK_ENDPOINT` 或发布配置注入真实 HTTPS 端点。
`feedback-server/image/{server.py,admin.html}` 必须与顶层源码逐字节一致（`test_server.py` 会做一致性断言）。
