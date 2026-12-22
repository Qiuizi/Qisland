FROM python:3.12-alpine

RUN adduser -D -u 1000 fb
WORKDIR /service
COPY --chown=fb:fb server.py admin.html ./
USER fb

ENV FEEDBACK_DB=/data/feedback.db \
    FEEDBACK_HOST=0.0.0.0 \
    FEEDBACK_PORT=8080
VOLUME /data
EXPOSE 8080

HEALTHCHECK --interval=60s --timeout=10s --start-period=10s --retries=3 \
  CMD python -c "import json,urllib.request as u; assert json.load(u.urlopen('http://127.0.0.1:8080/v1/health',timeout=5))['ok']"

CMD ["python", "server.py"]
