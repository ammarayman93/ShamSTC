using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ISPSystem.Models;
using System;
using System.IO;

namespace ISPSystem.Services
{
    public class PdfService
    {
        public PdfService()
        {
            QuestPDF.Settings.License = LicenseType.Community;
        }

        // كان المسار النسبي logo.png يمر مباشرة إلى QuestPDF، فأي إقلاع من مجلد لا
        // يحوي الصورة يرمي DocumentComposeException ويُسقط كل فاتورة pdf.
        private static string ResolveLogo()
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "logo.png"),
                Path.Combine(AppContext.BaseDirectory, "wwwroot", "logo.png"),
                "logo.png"
            };

            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }

            return null;
        }

        // ترتيب العناصر في هذا الملف معكوس عمداً: نسخة QuestPDF المستخدمة (2024.10.1)
        // لا تكشف اتجاهاً على الحاويات (TextDirection داخلية)، فالاتجاه يُضبط للنص فقط
        // من DefaultTextStyle أما التخطيط فيُبنى يميناً إلى يساراً بتبديل مواضع العناصر.
        // صورة الـ PDF تُرسم بـ Skia، وصور .NET الرسمية لا تحمل أي خط: بلا بديل
        // عربيّ تطبع الحاوية كل النص العربي كمربّعات حتى لو صحّ العرض على Windows.
        private const string ArabicFallback = "Noto Naskh Arabic";

        public byte[] GenerateInvoicePdf(Invoice invoice, Client client, Subscription subscription, Plan plan,
            CompanyBrand brand = null)
        {
            var logo = ResolveLogo();
            // بلا بطاقة هوية تُقرأ من الإعدادات تُطبع الفاتورة بالافتراضيات: المستند
            // لا يُصدر نصفه باسمٍ من الملف ونصفه باسمٍ من الجدول.
            brand ??= CompanyBrand.From(null);

            // مبلغ الفاتورة هو المرجع، لا سعر الباقة الحالي: الجدول كان يطبع plan.Price
            // والإجمالي يطبع invoice.Total، فخرج مستند برقمين مختلفين
            // (قياساً: 3700 في الجدول مقابل 0 في الإجمالي).
            var amount = invoice.Total;
            var subTotal = invoice.SubTotal != 0m ? invoice.SubTotal : amount;

            // سطرُ الصنفِ لا يُتركُ «اشتراك » بلا باقةٍ: بلا اشتراكٍ يُطبعُ ما كتبَه المحاسبُ
            // في ملاحظاتِ الفاتورةِ وصفاً للبند، وإلا فسطرُ رسومٍ عامٌّ بالمبلغِ نفسه.
            var lineItem = plan != null
                ? $"اشتراك {plan.Name}"
                : (string.IsNullOrWhiteSpace(invoice.Notes) ? "رسوم الخدمات" : invoice.Notes.Trim());

            var document = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(2, Unit.Centimetre);

                    // بلا هذا الاتجاه تُطبَع «سمة: قيمة» مقلوبة، لأن الأرقام والحروف
                    // اللاتينية تسبق النص العربي في خوارزمية bidi.
                    page.DefaultTextStyle(x => x.FontSize(11).FontFamily("Arial", ArabicFallback).DirectionFromRightToLeft());

                    // Header
                    page.Header()
                        .Row(row =>
                        {
                            var banner = row.ConstantItem(100);
                            if (logo != null) banner.Image(logo, ImageScaling.FitArea);
                            else banner.Text(brand.NameLatin).Bold().FontSize(12);

                            row.RelativeItem().AlignRight().Column(col =>
                            {
                                col.Item().Text(brand.Name).Bold().FontSize(20);
                                if (!string.IsNullOrWhiteSpace(brand.NameLatin))
                                    col.Item().Text(brand.NameLatin).FontSize(10);
                                if (brand.HasPhone) col.Item().Text($"هاتف: {brand.Phone}").FontSize(9);
                                if (brand.HasEmail) col.Item().Text($"البريد: {brand.Email}").FontSize(9);
                                if (brand.HasAddress) col.Item().Text($"العنوان: {brand.Address}").FontSize(9);
                            });
                        });

                    // Title
                    page.Content()
                        .PaddingVertical(1, Unit.Centimetre)
                        .Column(col =>
                        {
                            col.Item().AlignCenter().Text("فاتورة").Bold().FontSize(16);

                            col.Item().PaddingTop(10).Row(row =>
                            {
                                row.RelativeItem().Text($"تاريخ الإصدار: {invoice.Date:yyyy-MM-dd}");
                                row.RelativeItem().AlignRight().Text($"رقم الفاتورة: {invoice.InvoiceNumber}");
                            });

                            col.Item().PaddingTop(6).Row(row =>
                            {
                                row.RelativeItem().Text(
                                    invoice.IsPaid
                                        ? $"الحالة: مدفوعة في {invoice.PaidAt:yyyy-MM-dd}"
                                        : "الحالة: غير مدفوعة");
                                row.RelativeItem().AlignRight().Text($"تاريخ الاستحقاق: {invoice.DueDate:yyyy-MM-dd}");
                            });

                            // Client Info
                            col.Item().PaddingTop(10).BorderBottom(1).PaddingBottom(5).Text("بيانات العميل").Bold();
                            col.Item().Row(row =>
                            {
                                row.RelativeItem().Text($"الهاتف: {client.Phone}");
                                row.RelativeItem().AlignRight().Text($"الاسم: {client.FullName}");
                            });
                            col.Item().Row(row =>
                            {
                                row.RelativeItem().Text($"العنوان: {client.Address ?? "-"}");
                                row.RelativeItem().AlignRight().Text($"البريد: {client.Email ?? "-"}");
                            });

                            // Subscription Info
                            // الفاتورةُ قد تكون بلا اشتراكٍ (رسومُ تركيبٍ أو بندٌ يدويٌّ)، فكتلةُ
                            // الاشتراكِ تُطبعُ إن وُجدَ فقط — طباعةُ «-» في تاريخٍ تُصدّرُ مستنداً كاذباً.
                            var hasSubscription = subscription != null && plan != null;
                            if (hasSubscription)
                            {
                                col.Item().PaddingTop(10).BorderBottom(1).PaddingBottom(5).Text("بيانات الاشتراك").Bold();
                                col.Item().Row(row =>
                                {
                                    row.RelativeItem().Text($"السرعة: {plan.Speed}");
                                    row.RelativeItem().AlignRight().Text($"الباقة: {plan.Name}");
                                });
                                col.Item().Row(row =>
                                {
                                    row.RelativeItem().Text($"تاريخ الانتهاء: {subscription.EndDate:yyyy-MM-dd}");
                                    row.RelativeItem().AlignRight().Text($"تاريخ البدء: {subscription.StartDate:yyyy-MM-dd}");
                                });
                            }

                            // Items Table
                            col.Item().PaddingTop(10).Table(table =>
                            {
                                table.ColumnsDefinition(columns =>
                                {
                                    columns.RelativeColumn(1);
                                    columns.RelativeColumn(1);
                                    columns.RelativeColumn(1);
                                    columns.RelativeColumn(3);
                                    columns.ConstantColumn(30);
                                });

                                table.Header(header =>
                                {
                                    header.Cell().Background(Colors.Grey.Lighten2).Text("الإجمالي").Bold();
                                    header.Cell().Background(Colors.Grey.Lighten2).Text("السعر").Bold();
                                    header.Cell().Background(Colors.Grey.Lighten2).Text("الكمية").Bold();
                                    header.Cell().Background(Colors.Grey.Lighten2).Text("الصنف").Bold();
                                    header.Cell().Background(Colors.Grey.Lighten2).Text("#").Bold();
                                });

                                table.Cell().Text($"{amount:N0}");
                                table.Cell().Text($"{amount:N0}");
                                table.Cell().Text("1");
                                table.Cell().Text(lineItem);
                                table.Cell().Text("1");
                            });

                            // Totals
                            col.Item().PaddingTop(10).AlignLeft().Column(totals =>
                            {
                                if (subTotal != amount)
                                {
                                    totals.Item().Text($"المجموع الفرعي: {subTotal:N0} {brand.Currency}");

                                    if (invoice.Discount != 0m)
                                        totals.Item().Text($"الخصم: {invoice.Discount:N0} {brand.Currency}");

                                    if (invoice.Tax != 0m)
                                        totals.Item().Text($"الضريبة: {invoice.Tax:N0} {brand.Currency}");
                                }

                                totals.Item().PaddingTop(4).Text($"الإجمالي: {amount:N0} {brand.Currency}").Bold().FontSize(14);
                            });

                            if (!string.IsNullOrWhiteSpace(invoice.Notes))
                            {
                                col.Item().PaddingTop(10).Text($"ملاحظات: {invoice.Notes}").FontSize(9);
                            }

                            // تعليمات الدفع اختيارية: فراغها يعني سطراً فارغاً في مستند
                            // رسمي، فيُحذف الكتلة كلها بدل طباعة عنوانٍ بلا محتوى.
                            if (brand.HasPaymentInstructions)
                            {
                                col.Item().PaddingTop(12).BorderTop(1).PaddingTop(6).Column(pay =>
                                {
                                    pay.Item().Text("تعليمات الدفع").Bold().FontSize(9);
                                    pay.Item().Text(brand.PaymentInstructions).FontSize(9);
                                });
                            }

                            // Footer note
                            col.Item().PaddingTop(20).AlignCenter().Text($"شكراً لتعاملكم مع {brand.Name}").FontSize(10);
                        });

                    page.Footer()
                        .AlignCenter()
                        .Text(x =>
                        {
                            x.Span("صفحة ");
                            x.CurrentPageNumber();
                            x.Span(" من ");
                            x.TotalPages();
                        });
                });
            });

            return document.GeneratePdf();
        }

        public byte[] GenerateReportPdf(string title, string[][] data, string[] headers)
        {
            var document = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(2, Unit.Centimetre);
                    page.DefaultTextStyle(x => x.FontFamily("Arial", ArabicFallback).DirectionFromRightToLeft());

                    page.Header()
                        .AlignCenter()
                        .Text(title)
                        .Bold()
                        .FontSize(18);

                    page.Content()
                        .Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                foreach (var _ in headers)
                                    columns.RelativeColumn();
                            });

                            table.Header(header =>
                            {
                                foreach (var h in headers)
                                    header.Cell().Background(Colors.Grey.Lighten2).Text(h).Bold();
                            });

                            foreach (var row in data)
                            {
                                foreach (var cell in row)
                                    table.Cell().Text(cell);
                            }
                        });
                });
            });

            return document.GeneratePdf();
        }
    }
}
