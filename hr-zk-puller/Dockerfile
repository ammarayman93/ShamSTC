FROM python:3.12-alpine

RUN pip install --no-cache-dir "pyzk==0.9"

WORKDIR /app
COPY puller.py /app/puller.py

ENV PYTHONUNBUFFERED=1
CMD ["python", "-u", "/app/puller.py"]
