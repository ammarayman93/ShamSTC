using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ISPSystem.Services
{
    /// <summary>
    /// حدٌّ تصاعديٌّ على الدخولِ مقيَّدٌ بالاسمِ لا بالعنوانِ (البندُ 4.6): بعدَ ثلاثِ
    /// عثراتٍ على كلمةِ سرِّ اسمٍ بعينِهِ يطلبُ البابُ جوابَ سؤالٍ حسابيٍّ صغيرٍ قبلَ أن
    /// يُعيدَ النظرَ في الكلمةِ، وبعدَ ثمانٍ يقفلُ كما كانَ يقفلُ دائماً.
    ///
    /// لا reCAPTCHA ولا أيُّ طرفٍ ثالثٍ: الشبكةُ عندَنا لا تصلُ إلى Google بثباتٍ، فلا
    /// يُعقَلُ أن يتوقّفَ دخولُ اللوحةِ على خدمةٍ بعيدةٍ؛ والسؤالُ يُحسَبُ ويُرسَمُ هنا.
    /// والمفتاحُ الاسمُ لا IPُ لأنَّ خلفَ CGNAT مشتركينَ كثيرينَ على عنوانٍ واحدٍ — حدٌّ
    /// بالعنوانِ هنا يعاقبُ الجارَ على عثراتِ جارِهِ، وهوَ العطلُ الذي صُحِّحَ في سلّةِ
    /// الطلباتِ (#281) ولا يُعادُ صناعتُهُ في بابِ الدخولِ.
    ///
    /// ثلاثُ قواعدَ كما في <see cref="AuthSecurityService"/>:
    /// 1) الورقةُ مربوطةٌ بالنساجِ والاسمِ، فلا تُستعملُ ورقةُ اسمٍ لفتحِ بابِ اسمٍ آخرَ.
    /// 2) لا جوابَ محفوظاً: السؤالُ في الصفِّ والجوابُ محسوبٌ منهُ عندَ الفحصِ، فسرقةُ
    ///    القاعدةِ لا تُخرجُ «مفاتيحَ» أوراقٍ حيّةٍ، ولا وجهَ لتشفيرٍ لا سرَّ تحتهُ.
    /// 3) عطلُ القراءةِ لا يُغلقُ البابَ في وجهِ صاحبِهِ ولا يُفشلُ الدخولَ: الحارسُ يسقطُ
    ///    معلنّاً بسطرٍ في السجلِّ، وحدُّ الثمانِ البائدُ يبقى قائماً خلفَهُ.
    /// </summary>
    public class LoginCaptchaService
    {
        /// <summary>عثراتٌ على الاسمِ قبلَ أن يُطلَبَ الجوابُ. صفْرٌ أو أقلُّ = الحدُّ مطفأٌ.</summary>
        public const int DefaultAtFailures = 3;

        /// <summary>عمرُ الورقةِ: قصيرةٌ لأنَّها تُرى على شاشةٍ ولا تُرسَلُ في رسالةٍ.</summary>
        public const int PaperMinutes = 5;

        /// <summary>أجوبةٌ خاطئةٌ على الورقةِ وحدَها تموتُ بها، فلا تُخْمَنَ عليها مئةٌ.
        /// لكنَّ هذا السقفَ لا يُبلَّغُ من بابِ الدخولِ: الرفضُ هناك يمرُّ بـ<see cref="IssueAsync"/>
        /// الذي يُهلِكُ كلَّ ورقةٍ حيّةٍ للاسمِ قبلَ أن يصنعَ بدلَها، فحيّاً تسقطُ الورقةُ بجوابٍ
        /// واحدٍ مرفوضٍ؛ والعدُّ إلى الخمسةِ لا يظهرُ إلا في <c>LoginCaptchaTests</c> الذي ينادي
        /// <see cref="VerifyAsync"/> وحدَهُ.</summary>
        public const int MaxAnswersPerPaper = 5;

        public const string OpPlus = "+";
        public const string OpMinus = "-";
        public const string OpTimes = "×";

        private static readonly string[] Ops = { OpPlus, OpMinus, OpTimes };

        private readonly AppDbContext _db;
        private readonly AuditService _audit;
        private readonly ILogger<LoginCaptchaService> _logger;
        private readonly int _atFailures;

        public LoginCaptchaService(AppDbContext db, AuditService audit,
            IConfiguration config = null, ILogger<LoginCaptchaService> logger = null)
        {
            _db = db;
            _audit = audit;
            _logger = logger ?? NullLogger<LoginCaptchaService>.Instance;

            // السقفُ بابٌ تشغيليٌّ لا إعادةَ بناءٍ: «LoginGuard__CaptchaAtFailures» من البيئةِ.
            var raw = config?["LoginGuard:CaptchaAtFailures"];
            _atFailures = int.TryParse((raw ?? string.Empty).Trim(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var parsed) ? parsed : DefaultAtFailures;
        }

        /// <summary>كم عثرةً تُوجِبُ الجوابَ؟ (للتوثيقِ والاختبارِ، لا للاختزالِ في الشيفرةِ)</summary>
        public int AtFailures => _atFailures;

        public sealed class Paper
        {
            public string Id { get; set; }
            public string Svg { get; set; }
            public int ExpiresInSeconds { get; set; }
            public string Question { get; set; }
        }

        /// <summary>
        /// هل تُوجِبُ هذهِ الجولةُ جواباً؟ سؤالٌ بلا كتابةٍ: الاسمُ الذي لم يتعثّرْ بعدَ
        /// السقفِ لا يُرى عليهِ شيءٌ، والبابُ المطفأُ (صفرٌ أو أقلُّ) لا يسألُ أحداً.
        /// </summary>
        public bool IsRequired(AuthSecurityService.LockState gate)
        {
            if (_atFailures <= 0 || gate == null) return false;
            if (gate.Locked) return false;
            return gate.Attempts >= _atFailures;
        }

        /// <summary>
        /// ورقةٌ جديدةٌ للاسمِ المقصودِ وحدَهُ. الأوراقُ الحيّةُ القديمةُ تموتُ هنا: ورقتانِ
        /// مفتوحتانِ للاسمِ نفسِهِ فرصتانِ للتخمينِ على البابِ نفسِهِ، كما في أوراقِ الرمزِ.
        /// </summary>
        public async Task<Paper> IssueAsync(string accountType, string username, string ip)
        {
            if (_atFailures <= 0) return null;
            var name = Normalize(username);
            var now = DateTime.Now;

            try
            {
                await _db.LoginCaptchas
                    .Where(c => c.AccountType == accountType && c.Username == name && c.UsedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAt, now));

                // ما ماتَ قبلَ يومٍ لا سؤالَ عليهِ: الجدولُ يعملُ ولا يزدهرُ بالشواهدِ.
                await _db.LoginCaptchas
                    .Where(c => c.UsedAt != null && c.CreatedAt < now.AddDays(-1))
                    .ExecuteDeleteAsync();

                var (left, right, op) = NewQuestion();
                var token = AuthSecurityService.NewToken();

                _db.LoginCaptchas.Add(new LoginCaptcha
                {
                    TokenHash = AuthSecurityService.HashToken(token),
                    AccountType = accountType,
                    Username = name,
                    OperandLeft = left,
                    OperandRight = right,
                    Op = op,
                    CreatedAt = now,
                    ExpiresAt = now.AddMinutes(PaperMinutes),
                    Attempts = 0
                });
                await _db.SaveChangesAsync();

                var question = $"{left} {op} {right} = ?";
                return new Paper
                {
                    Id = token,
                    Question = question,
                    Svg = RenderSvg(question),
                    ExpiresInSeconds = PaperMinutes * 60
                };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "حدُّ الدخولِ: لم تُصدَرْ ورقةُ تحديٍ للاسمِ {User} ({Type}) — الحدُّ يسقطُ هذهِ المرةَ وحدَها، وحدُّ {Max} عثرةً باقٍ كما هو.",
                    username, accountType, AuthSecurityService.MaxFailures);
                return null;
            }
        }

        /// <summary>
        /// الجوابُ يُستهلكُ لا يُقرَأُ فقط: الورقةُ تُغلَقُ عندَ أولِ نجاحٍ، وتموتُ بخامسةِ
        /// خاطئةٍ أو بانتهاءِ عمرِها، ولا تُقبلُ على اسمٍ غيرِ الاسمِ الذي صُدِرَتْ لهُ.
        /// الرفضُ لا يلمسُ عدّادَ الكلمةِ: جوابٌ خاطئٌ في الصورةِ ليس تخميناً لسرٍّ.
        /// </summary>
        public async Task<bool> VerifyAsync(string paperId, string answer, string accountType, string username, string ip)
        {
            if (_atFailures <= 0) return true;
            var name = Normalize(username);

            try
            {
                if (string.IsNullOrWhiteSpace(paperId) || paperId.Length > 128) return false;
                var hash = AuthSecurityService.HashToken(paperId.Trim());
                var now = DateTime.Now;

                var paper = await _db.LoginCaptchas
                    .FirstOrDefaultAsync(c => c.TokenHash == hash && c.UsedAt == null);

                if (paper == null) return false;
                if (paper.ExpiresAt <= now) return false;
                if (!string.Equals(paper.AccountType, accountType, StringComparison.Ordinal)) return false;
                if (!string.Equals(paper.Username, name, StringComparison.Ordinal)) return false;

                var given = ParseDigits(answer);
                if (!given.HasValue || given.Value != paper.Answer)
                {
                    paper.Attempts += 1;
                    if (paper.Attempts >= MaxAnswersPerPaper)
                    {
                        paper.UsedAt = now;
                        paper.UsedIp = Cut(ip, 45);
                    }
                    await _db.SaveChangesAsync();
                    return false;
                }

                paper.UsedAt = now;
                paper.UsedIp = Cut(ip, 45);
                await _db.SaveChangesAsync();
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "حدُّ الدخولِ: لم تُقرَأْ ورقةُ التحديِ للاسمِ {User} ({Type}) — الحارسُ سقطَ صامتاً هذهِ المرةَ؛ إن استمرَّ العطلُ فالبابُ بلا حدٍّ تصاعديٍّ وحدُّ {Max} عثرةً وحدَهُ حاجزٌ.",
                    username, accountType, AuthSecurityService.MaxFailures);
                return true;
            }
        }

        // ------------------------------------------------------------------- السؤالُ

        private static (int left, int right, string op) NewQuestion()
        {
            var op = Ops[RandomNumberGenerator.GetInt32(Ops.Length)];

            if (op == OpTimes)
            {
                // رقمَانِ من رقمينِ في الضربِ يُعطيَانِ حتى 81 خانةً للتخمينِ؛ بلا صفرٍ ولا
                // واحدٍ لأنَّهما يُبطِلانِ السؤالَ (الناتجُ معلومٌ من عاملٍ واحدٍ).
                return (RandomNumberGenerator.GetInt32(2, 10), RandomNumberGenerator.GetInt32(2, 10), op);
            }

            var left = RandomNumberGenerator.GetInt32(11, 100);
            var right = op == OpMinus
                ? RandomNumberGenerator.GetInt32(1, left)
                : RandomNumberGenerator.GetInt32(11, 100);
            return (left, right, op);
        }

        /// <summary>
        /// رسمٌ نصّيٌّ لا صورةٌ نقطيةٌ: لا System.Drawing ولا خطٌّ مثبَّتٌ على الخادمِ —
        /// المتصفّحُ يملكُ الحروفَ. أرقامٌ مُائلةٌ وخطوطٌ مشوّشةٌ تكفيانِ لصائدٍ آليٍّ يقرأُ
        /// النصَّ من الصورةِ، ولا يحجبانِ رقماً عن عينِ بشرٍ.
        /// </summary>
        private static string RenderSvg(string question)
        {
            var sb = new StringBuilder(640);
            sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"230\" height=\"64\" ");
            sb.Append("viewBox=\"0 0 230 64\" direction=\"ltr\" role=\"img\" aria-label=\"").Append(question).Append("\">");
            sb.Append("<rect width=\"230\" height=\"64\" fill=\"#f6f8fb\"/>");

            for (var i = 0; i < 4; i++)
            {
                var y1 = RandomNumberGenerator.GetInt32(0, 64);
                var y2 = RandomNumberGenerator.GetInt32(0, 64);
                sb.Append("<line x1=\"0\" y1=\"").Append(y1)
                  .Append("\" x2=\"230\" y2=\"").Append(y2)
                  .Append("\" stroke=\"#c3ccd8\" stroke-width=\"1\"/>");
            }

            // كلُّ محرفٍ على حالِهِ: ميلٌ خفيفٌ ومسافةٌ ثابتةٌ، والاتجاهُ من اليسارِ إلى
            // اليمينِ صريحٌ في svg حتى لا يقلبَها سياقٌ عربيٌّ حولَ العنصرِ.
            var x = 14;
            foreach (var ch in question)
            {
                var tilt = RandomNumberGenerator.GetInt32(-11, 12);
                var dy = RandomNumberGenerator.GetInt32(38, 47);
                sb.Append("<text x=\"").Append(x).Append("\" y=\"").Append(dy)
                  .Append("\" transform=\"rotate(").Append(tilt).Append(' ').Append(x).Append(' ').Append(dy)
                  .Append(")\" font-family=\"monospace\" font-size=\"27\" fill=\"#1f3550\">")
                  .Append(Escape(ch)).Append("</text>");
                x += ch == ' ' ? 11 : 21;
            }

            sb.Append("</svg>");
            return sb.ToString();
        }

        private static string Escape(char ch) => ch switch
        {
            '<' => "&lt;",
            '>' => "&gt;",
            '&' => "&amp;",
            '"' => "&quot;",
            '×' => "&#215;",
            _ => ch.ToString()
        };

        /// <summary>
        /// الأرقامُ كما تُكتَبُ لا كما تُنطَقُ: أصابعٌ على لوحةٍ عربيةٍ تُخرجُ «٧» و«7» معاً،
        /// ومن رُفِضَ جوابُهُ لأنَّ جوالَهُ كتبَ الأرقامَ الهنديةَ سيعدُّ الحدَّ عطلاً لا حمايةً.
        /// </summary>
        private static int? ParseDigits(string raw)
        {
            var text = (raw ?? string.Empty).Trim();
            if (text.Length == 0 || text.Length > 9) return null;

            var sb = new StringBuilder(text.Length);
            foreach (var ch in text)
            {
                if (ch >= '0' && ch <= '9') sb.Append(ch);
                else if (ch >= '٠' && ch <= '٩') sb.Append((char)('0' + (ch - '٠')));
                else if (ch == '-' && sb.Length == 0) sb.Append('-');
                else if (char.IsWhiteSpace(ch)) continue;
                else return null;
            }

            return sb.Length > 0 && int.TryParse(sb.ToString(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var value) ? value : (int?)null;
        }

        private static string Normalize(string username)
        {
            var trimmed = (username ?? string.Empty).Trim();
            return trimmed.Length <= 100 ? trimmed : trimmed.Substring(0, 100);
        }

        private static string Cut(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return value;
            return value.Length <= max ? value : value.Substring(0, max - 1) + "…";
        }
    }
}
