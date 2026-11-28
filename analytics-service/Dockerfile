# خدمةٌ داخليةٌ بحتة: لا منفذَ منشوراً في compose، ولا مستخدمَ root في الحاوية.
FROM python:3.12-slim

ENV PYTHONUNBUFFERED=1 \
    PYTHONDONTWRITEBYTECODE=1 \
    PIP_NO_CACHE_DIR=1

WORKDIR /srv/analytics

COPY requirements.txt ./
RUN pip install --no-cache-dir -r requirements.txt

COPY app ./app
COPY serve.py ./

RUN useradd --system --create-home --uid 10002 analytics
USER analytics

# لا EXPOSE: التعريضُ قرارُ مُشرِّعِ الشبكة لا قرارُ الصورة.
HEALTHCHECK --interval=30s --timeout=5s --start-period=15s \
    CMD ["python", "-c", "import urllib.request,sys; sys.exit(0 if urllib.request.urlopen('http://127.0.0.1:8000/live', timeout=3).status==200 else 1)"]

CMD ["python", "serve.py"]
