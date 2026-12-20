using System;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using ISPSystem.Data;
using Microsoft.Extensions.Logging;

namespace ISPSystem
{
    public class Program
    {
        public static void Main(string[] args)
        {
            // رسائل الإقلاع عربية، ومن بلا هذا السطر تُكتب في journald/docker logs مكسورة
            Console.OutputEncoding = Encoding.UTF8;

            IHost host;
            try
            {
                host = CreateHostBuilder(args).Build();
            }
            catch (Exception ex)
            {
                // ConfigureServices يفشل هنا (مثلاً Jwt:Key أقصر من 32 حرفاً) فمهما كان
                // الإقلاع: رسالة واحدة تقول السبب، لا stack trace يخلط المشغّل.
                Console.WriteLine($"⛔ التطبيق لم يقلع: {ex.Message}");
                Console.WriteLine(ex.InnerException?.Message ?? "");
                Environment.Exit(1);
                return;
            }

            using (var scope = host.Services.CreateScope())
            {
                var services = scope.ServiceProvider;
                var logger = services.GetRequiredService<ILogger<Program>>();
                try
                {
                    var context = services.GetRequiredService<AppDbContext>();

                    // إنشاء الجداول إذا ما كانت موجودة
                    context.Database.EnsureCreated();

                    // إضافة الجداول والأعمدة الجديدة على قاعدة موجودة (EnsureCreated لا يفعلها)
                    DatabaseUpgrader.Upgrade(context, services.GetRequiredService<IConfiguration>());

                    // إضافة البيانات الأولية (Admin + Plans)
                    SeedData.Initialize(services);

                    // بذرُ الجيوب بعد SeedData لا في Upgrade وحدها: المدير الأول
                    // يُنشَأ هنا بعد أن يكون Upgrade قد مرّ على جدول الموظفين الفارغ،
                    // فبلا هذا السطر يبقى بلا عهدةٍ حتى إعادة الإقلاع التالية.
                    var seededWallets = ISPSystem.Services.CustodyBoxes
                        .EnsureAllActiveAsync(context).GetAwaiter().GetResult();
                    if (seededWallets > 0)
                        logger.LogInformation("أُنشئت {Count} عهدةَ صندوقٍ عند الإقلاع", seededWallets);
                }
                catch (Exception ex)
                {
                    // الاستمرار في الإقلاع مقصود: عطل عابر في القاعدة لا يجب أن يوقف الموقع.
                    // لكن الاكتفاء بـ ex.Message وحده كان يترك نصف المخطط ناقصاً بلا أثر
                    // يُراجع لاحقاً، فالاستثناء كاملاً يُسجَّل ويُعلَّن في /api/schema/status.
                    DatabaseUpgrader.RecordStartupFailure(ex);
                    logger.LogCritical(ex,
                        "تهيئة قاعدة البيانات لم تكتمل — التطبيق يقلع ومخططه ناقص. التفاصيل: GET /api/schema/status");
                }

                try
                {
                    // الأرصدة القديمة كانت رقماً في البطاقة فقط. الترحيل مرةٌ واحدة:
                    // ما إن وُجدت حركة حتى يتجاهل المنفذ نفسه، فلا تتضاعف الأرصدة
                    // عند كل إقلاع ولا يحتاج أحدٌ تشغيل ترحيل يدوي.
                    var stock = services.GetRequiredService<ISPSystem.Services.StockService>();
                    var migrated = stock.SeedLegacyStockAsync().GetAwaiter().GetResult();
                    if (migrated > 0)
                        logger.LogWarning("تم ترحيل أرصدة {Count} مادة إلى المستودع الرئيسي بحركة افتتاحية", migrated);
                }
                catch (Exception ex)
                {
                    // نفس قرار ترقية المخطط: الإقلاع لا يتوقف لأجل سجل المستودعات،
                    // والفجوة تُردّ من صفحة الأرصدة (POST /api/stock/reconcile).
                    DatabaseUpgrader.RecordStartupFailure(ex);
                    logger.LogError(ex, "ترحيل الأرصدة القديمة إلى المستودعات لم يكتمل — تُردّ من /api/stock/reconcile");
                }
            }

            host.Run();
        }

        public static IHostBuilder CreateHostBuilder(string[] args) =>
            Host.CreateDefaultBuilder(args)
                .ConfigureHostOptions(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30))
                // الإعداداتُ تُقرأ من مجلد العمل لا من جوار البرنامج: من أطلق
                // `dotnet /مسار/ISPSystem.dll` من خارج مجلده يقلع التطبيق بملف إعداداتٍ
                // غائب — توكناتٌ بلا جمهورٍ ترفضها كلُّ شاشة بعد كل دخول، وعمّالٌ تظنّ
                // نفسها مطفأة. الجذرُ يُثبَّت جوارَ الملف فلا يتغيّر السلوكُ بمكان الإقلاع.
                .UseContentRoot(AppContext.BaseDirectory)
                .ConfigureWebHostDefaults(webBuilder =>
                {
                    webBuilder.UseStartup<Startup>();
                })
                .ConfigureLogging(logging =>
                {
                    logging.ClearProviders();
                    logging.AddConsole();
                });
    }
}