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
python3 test_server.py      # 34 项检查，全部通过输出 SERVER_TESTS_OK
```

## 接口

| 方法 | 路径 | 鉴权 | 说明 |
|---|---|---|---|
| GET | /v1/health | 无 | 健康检查（含 DB 连通） |
| POST | /v1/feedback | 无 | 软件内反馈提交（限 5 条/IP/分钟，8KB 上限，Idempotency-Key 去重） |
| POST | /v1/feedback/web | 无 | 官网问卷提交（来源强制 web） |
| GET | /admin | 无（静态页） | 管理页 HTML（数据接口仍需密钥） |
| GET | /admin/stats | Bearer | 统计：总量、7/30 天、平均分、星级分布、版本对比、高频标签 |
| GET | /admin/list | Bearer | 分页/筛选（status/kind/version/q） |
| PATCH | /admin/status?id=N | Bearer | 改状态/内部备注/关联版本 |
| GET | /admin/export | Bearer | CSV 导出（防公式注入） |

提交字段（全部最小化收集，不含 IP / 设备标识 / 用户路径）：
`idempotency_key, app_version, kind(star rating|suggestion|bug|performance|ui|plugin|other), stars(1-5 可空), tags(≤8×40 字符), note(≤1000 字符 可空), source`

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
