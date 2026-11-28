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

# 1812 مصادقة، 1813 محاسبة، 3799 لتغيير السرعة/الفصل الفوري (CoA)
EXPOSE 1812/udp 1813/udp 3799/udp

ENTRYPOINT ["/usr/local/bin/shamstc-radius-entrypoint.sh"]
CMD []
