FROM freeradius/freeradius-server:latest

USER root

RUN apt-get update && apt-get install -y --no-install-recommends \
    freeradius-mysql \
    default-mysql-client \
    && rm -rf /var/lib/apt/lists/*

# لا نسخ لأي ملف فيه كلمة مرور: clients.conf و sql تُولَّد من البيئة عند الإقلاع
COPY entrypoint.sh /usr/local/bin/shamstc-radius-entrypoint.sh
RUN chmod 755 /usr/local/bin/shamstc-radius-entrypoint.sh

# تفعيل وحدة sql في موقع default
RUN if [ -f /etc/freeradius/sites-available/default ]; then \
      sed -i 's/^\s*#\s*sql$/        sql/g' /etc/freeradius/sites-available/default ; \
      sed -i 's/^\s*#\s*sql$/        sql/g' /etc/freeradius/sites-enabled/default 2>/dev/null || true ; \
    fi

RUN if [ -f /etc/freeradius/radiusd.conf ]; then \
      sed -i 's/require_message_authenticator = yes/require_message_authenticator = no/g' /etc/freeradius/radiusd.conf || true ; \
    fi

# radpostauth كان يكتب كلمة المرور نصّاً صريحاً في عمود pass: الاستعلامُ المولَّد
# من الحزمة يصرّح '%{%{User-Password}:-%{Chap-Password}}' (سطر 690 من
# mods-config/sql/main/mysql/queries.conf، مقيسٌ بقبولٍ حقيقي 2026-12-01).
# السجلُّ يبقى كما هو — اسمٌ ونوعُ الردّ ووقتُه تكفي لكشف المحاولات — والسرُّ لا
# يدخل القاعدة. الفحصُ قبلَ الاستبدالِ وبعده مقصود: إن غيّرت الحزمةُ النصَّ في
# نسخةٍ قادمةٍ يفشل البناءُ بصوتٍ عالٍ بدل أن يعود التسريبُ صامتاً.
RUN set -eu; F=/etc/freeradius/mods-config/sql/main/mysql/queries.conf; \
    grep -q "'%{%{User-Password}:-%{Chap-Password}}'" "$F"; \
    sed -i "s|'%{%{User-Password}:-%{Chap-Password}}'|'SQL-Removed'|g" "$F"; \
    grep -q "'SQL-Removed'" "$F"

COPY patch-username-policy.sh /usr/local/bin/shamstc-patch-username-policy.sh
RUN sh /usr/local/bin/shamstc-patch-username-policy.sh /etc/freeradius/policy.d/filter

# 1812 مصادقة، 1813 محاسبة، 3799 لتغيير السرعة/الفصل الفوري (CoA)
EXPOSE 1812/udp 1813/udp 3799/udp

ENTRYPOINT ["/usr/local/bin/shamstc-radius-entrypoint.sh"]
CMD []
