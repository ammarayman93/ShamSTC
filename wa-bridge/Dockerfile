FROM python:3.12-alpine

WORKDIR /app
COPY bridge.py .

ENV PYTHONUNBUFFERED=1
EXPOSE 8099

HEALTHCHECK --interval=60s --timeout=8s --start-period=10s \
  CMD wget -qO- http://127.0.0.1:8099/health >/dev/null || exit 1

CMD ["python", "bridge.py"]
