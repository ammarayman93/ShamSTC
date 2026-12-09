# ============================================================================
# واجهة ShamSTC: بناء Vite ثم تقديم ثابت من Nginx.
# في الإنتاج المسارات نسبية (/api و /hubs) فلا حاجة لأي متغير بناء — انظر nginx.conf.
# ============================================================================

# Stage 1: Build
FROM node:24-alpine AS builder

WORKDIR /app

# نسخ ملفات التعريف
COPY package.json package-lock.json ./

# package-lock.json متتبَّع، لذا npm ci لا npm install: البناء يطابق ما طُوّر عليه حرفياً
RUN npm ci --no-audit --no-fund

# نسخ باقي ملفات المشروع
COPY . .

# تنفيذ البناء
RUN npm run build

# Stage 2: Serve
FROM nginx:1.27-alpine

# نسخ ملفات الموقع
COPY --from=builder /app/dist /usr/share/nginx/html
COPY nginx.conf /etc/nginx/nginx.conf
# ملفٌ مضمَّنٌ في nginx.conf برؤوسِ الأمانِ — بلا هذهِ النسخةِ يفشلُ nginx في
# الإقلاعِ عندَ تحميلِ الإعدادِ (include غيرُ موجود)، فلا تُخدَّمُ الواجهةُ أصلاً.
COPY security-headers.conf /etc/nginx/security-headers.conf

# إعداد الصورة الافتراضي يستمع على 80؛ المنصة تخرج على 8080 (منفذ الواجهة في compose)
RUN sed -i 's/listen       80;/listen       8080;/g' /etc/nginx/conf.d/default.conf

EXPOSE 8080
CMD ["nginx", "-g", "daemon off;"]
