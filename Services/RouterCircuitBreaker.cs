#nullable disable
using System;
using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// استثناء مؤقت لراوترٍ لا يستجيب. بلا هذا، كل لوحة تلمس الراوترات تنتظر
    /// مهلة الاتصال واحدة تلو الأخرى: برجٌ ميتٌ واحد كان يوقف «المشتركون النشطون»
    /// دقائق، وحلقة التلمترية كانت تتأخّر عن كل الأبراج الحيّة.
    ///
    /// يُغلق المسار بعد فشلين متتابعين ثم يفتح بعد برادٍ قصير (نصف مفتوح: فشلٌ
    /// واحد يعيده مقفولاً)، فراوترٌ عاد للعمل يدخل من جديد دون انتظار يد المشغّل.
    /// </summary>
    public class RouterCircuitBreaker
    {
        private sealed class State
        {
            public int Failures;
            public DateTime? OpenedUtc;
        }

        private readonly ConcurrentDictionary<string, State> _states = new();
        private readonly int _threshold;
        private readonly int _breakSeconds;
        private readonly ILogger<RouterCircuitBreaker> _logger;

        public RouterCircuitBreaker(IConfiguration config, ILogger<RouterCircuitBreaker> logger)
        {
            _threshold = Math.Max(1, config.GetValue<int?>("MikroTik:FailThreshold") ?? 3);
            _breakSeconds = Math.Max(5, config.GetValue<int?>("MikroTik:BreakSeconds") ?? 60);
            _logger = logger;
        }

        private static string Key(string host, int port) => $"{host}:{port}";

        /// <summary>يرمي استثناءً عربياً إذا كان الراوتر مستثنىً الآن.</summary>
        public void EnsureClosed(string host, int port)
        {
            if (host == null) return;
            if (!_states.TryGetValue(Key(host, port), out var s)) return;

            var opened = s.OpenedUtc;
            if (opened == null) return;

            var until = opened.Value.AddSeconds(_breakSeconds);
            if (DateTime.UtcNow < until)
            {
                var left = (int)Math.Ceiling((until - DateTime.UtcNow).TotalSeconds);
                throw new Exception(
                    $"{host}:{port} مستثنى مؤقتاً بعد {s.Failures} فشل متتابع — إعادة المحاولة خلال {left} ثانية");
            }

            // البراد انتهى: نصف مفتوح — فشلٌ واحد يعيده مقفولاً، ونجاحٌ يمسحه.
            lock (s)
            {
                s.OpenedUtc = null;
                s.Failures = _threshold - 1;
            }
        }

        public void RecordFailure(string host, int port)
        {
            if (host == null) return;
            var s = _states.AddOrUpdate(Key(host, port), _ => new State(), (_, old) => old);
            lock (s)
            {
                s.Failures++;
                if (s.Failures >= _threshold && s.OpenedUtc == null)
                {
                    s.OpenedUtc = DateTime.UtcNow;
                    _logger.LogWarning(
                        "MikroTik {Host}:{Port} مستثنى {Seconds} ثانية بعد {Failures} فشل متتابع",
                        host, port, _breakSeconds, s.Failures);
                }
            }
        }

        public void RecordSuccess(string host, int port)
        {
            if (host == null) return;
            _states.TryRemove(Key(host, port), out _);
        }

        /// <summary>للفحص اليدوي بعد إصلاح الجهاز أو في القياسات.</summary>
        public void Reset(string host = null, int? port = null)
        {
            if (host == null) { _states.Clear(); return; }
            _states.TryRemove(Key(host, port ?? 8728), out _);
        }

        /// <summary>
        /// هل المسارُ مقفلٌ الآن؟ سؤالٌ بلا أثرٍ على الحالة: الجامعُ لا يطرقُ مستثنىً ولا
        /// يكتبُ في التاريخِ عطباً لم يقع، فالاستثناءُ قرارٌ بالانتظارِ لا دليلُ موت.
        /// </summary>
        public bool IsOpen(string host, int port)
        {
            if (host == null) return false;
            if (!_states.TryGetValue(Key(host, port), out var s)) return false;
            lock (s)
                return s.OpenedUtc != null && DateTime.UtcNow < s.OpenedUtc.Value.AddSeconds(_breakSeconds);
        }
    }
}
