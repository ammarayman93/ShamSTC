FROM python:3.12-alpine

WORKDIR /app
# الزبونُ يركبُ مع الجسرِ لأنَّ بابَ /notify لا يُفتَحُ إلا من حلقةِ الوصولِ: من داخلِ
# الحاويةِ يكونُ مصدرُ الصلةِ 127.0.0.1 حقّاً، فلا منفذَ منشوراً ولا استثناءً في الشبكةِ (#252).
COPY bridge.py notify_cli.py ./

ENV PYTHONUNBUFFERED=1
EXPOSE 8099

HEALTHCHECK --interval=60s --timeout=8s --start-period=10s \
  CMD wget -qO- http://127.0.0.1:8099/health >/dev/null || exit 1

CMD ["python", "bridge.py"]
