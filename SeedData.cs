using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;

namespace ISPSystem
{
    public static class SeedData
    {
        public static void Initialize(IServiceProvider serviceProvider)
        {
            // بلا using: السياق من الحاوية، ومن يُلغِيه هنا يُلغِيه لكل من يأتي بعده
            // في نفس النطاق — فكل خدمة تُبنى على AppDbContext ستقرأ ObjectDisposed.
            var context = serviceProvider.GetRequiredService<AppDbContext>();
            var passwordService = serviceProvider.GetRequiredService<PasswordService>();
            var config = serviceProvider.GetRequiredService<IConfiguration>();

            // كلمات المرور الافتراضية (admin123/…) كانت تُنشأ على أي قاعدة فاضية، فصار
            // admin/admin123 باباً معروفاً على لوحة ISP. البذرة الآن خلف مفتاح صريح للتطوير فقط.
            var allowDemoAccounts = config.GetValue("Seed:AllowDemoAccounts", false);

            // ========== إنشاء الموظفين (Users) ==========
            if (!context.Users.Any())
            {
                if (!allowDemoAccounts)
                {
                    Console.WriteLine("ℹ️ لا بذرة حسابات: أنشئ أول مدير عبر POST /api/auth/register " +
                        "(مسموح بلا تسجيل دخول ما دام جدول Users فاضي، وبعدها يطلب دور Admin).");
                }
                else
                {
                    var users = new[]
                    {
                        new User
                        {
                            Username = "admin",
                            Password = passwordService.Hash("admin123"),
                            FullName = "مدير النظام",
                            Phone = "123456789",
                            Email = "admin@sham.net",
                            Role = "Admin",
                            Status = "Active",
                            CreatedAt = DateTime.Now
                        },
                        new User
                        {
                            Username = "accountant",
                            Password = passwordService.Hash("accountant123"),
                            FullName = "محاسب النظام",
                            Phone = "123456788",
                            Email = "accountant@sham.net",
                            Role = "Accountant",
                            Status = "Active",
                            CreatedAt = DateTime.Now
                        },
                        new User
                        {
                            Username = "employee",
                            Password = passwordService.Hash("employee123"),
                            FullName = "موظف خدمة عملاء",
                            Phone = "123456787",
                            Email = "employee@sham.net",
                            Role = "Employee",
                            Status = "Active",
                            CreatedAt = DateTime.Now
                        }
                    };

                    context.Users.AddRange(users);
                    Console.WriteLine("⚠️ Seed:AllowDemoAccounts=true — حُسبت حسابات بكلمات مرور افتراضية، " +
                        "غيرها فوراً ولا تترك هذا المفتاح على الإنتاج.");
                }
            }
            else
            {
                // كشف صامت→مسموع: هل ما زال أي حساب حيّ يقبل إحدى كلمات البذرة القديمة؟
                var defaults = new (string user, string pass)[]
                {
                    ("admin", "admin123"), ("accountant", "accountant123"), ("employee", "employee123")
                };
                foreach (var (username, pass) in defaults)
                {
                    var u = context.Users.FirstOrDefault(x => x.Username == username && x.Status == "Active");
                    if (u != null && passwordService.Verify(pass, u.Password))
                        Console.WriteLine($"⛔ تحذير أمني: الحساب {username} ما زال على كلمة مرور البذرة الافتراضية — غيّرها الآن.");
                }
            }

            // ========== إنشاء العملاء (Clients) ==========
            if (allowDemoAccounts && !context.Clients.Any())
            {
                for (int i = 1; i <= 10; i++)
                {
                    context.Clients.Add(new Client
                    {
                        Username = $"sham.net@0102088503-{i}",
                        Password = passwordService.Hash($"client{i}123"),
                        FullName = $"عميل تجريبي {i}",
                        Phone = $"09{i:0000000}",
                        Email = $"client{i}@sham.net",
                        MacAddress = $"00:11:22:33:44:{i:00}",
                        IpAddress = $"10.126.211.{100 + i}",
                        Address = $"دمشق، سوريا",
                        Status = "Active",
                        CreatedAt = DateTime.Now.AddDays(-i)
                    });
                }
                Console.WriteLine("✅ Sample clients created (demo accounts enabled)");
            }

            // ========== إنشاء الباقات ==========
            if (!context.Plans.Any())
            {
                var plans = new[]
                {
                    new Plan { Name = "2Mb/s (Damascus) 2025", Speed = "2Mb/s", Price = 1100, DurationDays = 30, IsActive = true, SortOrder = 1 },
                    new Plan { Name = "4Mb/s (Damascus) 2025", Speed = "4Mb/s", Price = 1500, DurationDays = 30, IsActive = true, SortOrder = 2 },
                    new Plan { Name = "8Mb/s (Damascus) 2025", Speed = "8Mb/s", Price = 2200, DurationDays = 30, IsActive = true, SortOrder = 3 },
                    new Plan { Name = "16Mb/s (Damascus) 2025", Speed = "16Mb/s", Price = 3700, DurationDays = 30, IsActive = true, SortOrder = 4 }
                };
                context.Plans.AddRange(plans);
                Console.WriteLine("✅ Default plans created");
            }

            // ========== شجرة الحسابات + الصناديق ==========
            AccountingSeed.Seed(context);
            PermissionSeed.Seed(context);

            context.SaveChanges();
        }
    }
}