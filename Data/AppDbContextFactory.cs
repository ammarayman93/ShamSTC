using System;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ISPSystem.Services;

namespace ISPSystem.Data
{
    public class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext(string[] args)
        {
            var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();

            // نصُّ الاتصالِ لوقتِ التصميمِ من البيئةِ وحدَها: كلمةُ مرورٍ مكتوبةٌ هنا
            // تدخلُ git العامَّ وتبقى فيه حتى بعدَ الحذفِ — فالأداةُ (dotnet ef) تُنادى
            // على جهازٍ فيه .env أو متغيّراتُ النشرِ نفسُها التي يقرأها Startup.cs.
            var password = Environment.GetEnvironmentVariable("DB_PASSWORD");
            var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
                ?? (string.IsNullOrEmpty(password) ? null : string.Format(
                       "Server={0};Port={1};Database={2};User={3};Password={4};",
                       Environment.GetEnvironmentVariable("DB_HOST") ?? "localhost",
                       Environment.GetEnvironmentVariable("DB_PORT") ?? "3306",
                       Environment.GetEnvironmentVariable("DB_NAME") ?? "isp_system",
                       Environment.GetEnvironmentVariable("DB_USER") ?? "isp_user",
                       password));

            if (connectionString == null)
                throw new InvalidOperationException(
                    "لا نصَّ اتصالٍ لوقتِ التصميمِ: اضبطْ ConnectionStrings__DefaultConnection أو DB_PASSWORD (وDB_HOST/DB_NAME/DB_USER إن اختلفت).");

            optionsBuilder.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString));

            // حزمة مفاتيح مؤقتة — وقت التصميم فقط، ولا تُخزَّن أي قيمة هنا
            var services = new ServiceCollection();
            services.AddDataProtection();
            var provider = services.BuildServiceProvider();
            var secrets = new SecretProtector(
                provider.GetRequiredService<IDataProtectionProvider>(),
                NullLogger<SecretProtector>.Instance);

            return new AppDbContext(optionsBuilder.Options, secrets);
        }
    }
}
