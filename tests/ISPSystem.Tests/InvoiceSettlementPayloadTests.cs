using System.Text.Json;
using System.Text.Json.Serialization;
using ISPSystem.DTOs;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// جسَدُ الطلبِ الذي تكتبُهُ شاشةُ الفاتورةِ يُقاسُ كما هوَ، لا بنسخةٍ أجملَ منها: بيعٌ نقديٌّ
/// بالليرةِ لا سعرَ تسويةٍ لهُ، فتُرسلُ الشاشةُ الحقلَ فارغاً لتقولَ «خذْ سعرَ اليومِ». عقدٌ
/// رقمِيٌّ لا يقبلُ الفراغَ كانَ يقطعُ الطلبَ في البابِ قبلَ أنْ يقرأَهُ المحاسبُ، فتُرفَضُ
/// أقومُ عمليةٍ في المتجرِ وتظهرُ رسالةٌ عن رقمٍ لا تُفسِّرُ أيَّ خانةٍ عنَت.
/// الفراغُ هنا قرارٌ مسموعٌ لا جهلٌ: رقمٌ مُرسَلٌ يبقى رقماً، وغائبٌ لا يُخالُ عليهِ صفرٌ
/// مُقنَّعٌ لأنَّ الصفرَ في بابِ التسويةِ معناهُ «سعرٌ واحدٌ للدولارِ».
/// </summary>
public sealed class InvoiceSettlementPayloadTests
{
    private static readonly JsonSerializerOptions Pipeline =
        new(JsonSerializerDefaults.Web) { ReferenceHandler = ReferenceHandler.IgnoreCycles };

    [Fact]
    public void ALiraCashSaleWithNoSettlementRateBinds()
    {
        var dto = JsonSerializer.Deserialize<CreateSalesInvoiceDto>("""
            {"invoiceNumber":null,"clientId":null,"clientName":"زبونٌ نقديٌّ","clientPhone":null,
             "tax":0,"discount":0,"paymentStatus":"Paid","paidAmount":null,"cashBoxId":2,
             "notes":null,"currency":"SYP","exchangeRate":0,"paymentChannel":"Cash",
             "paymentReference":null,"settlementCurrency":null,"settlementRate":null,
             "items":[{"productId":7,"quantity":2,"unitPrice":40000}]}
            """, Pipeline);

        Assert.NotNull(dto);
        Assert.Null(dto.SettlementRate);
        Assert.Equal("SYP", dto.Currency);
        var line = Assert.Single(dto.Items);
        Assert.Equal(2m, line.Quantity);
        Assert.Equal(40000m, line.UnitPrice);
    }

    [Fact]
    public void ALiraCashPurchaseWithNoSettlementRateBinds()
    {
        var dto = JsonSerializer.Deserialize<CreatePurchaseInvoiceDto>("""
            {"invoiceNumber":null,"supplierName":"مورّدٌ","supplierPhone":null,
             "tax":0,"discount":0,"paymentStatus":"Paid","paidAmount":null,"cashBoxId":null,
             "notes":null,"currency":"SYP","paymentChannel":"Cash",
             "paymentReference":null,"settlementCurrency":null,"settlementRate":null,
             "items":[{"productId":7,"quantity":3,"unitCost":18000}]}
            """, Pipeline);

        Assert.NotNull(dto);
        Assert.Null(dto.SettlementRate);
        Assert.Equal(0m, dto.ExchangeRate);
        var line = Assert.Single(dto.Items);
        Assert.Equal(3m, line.Quantity);
        Assert.Equal(18000m, line.UnitCost);
    }

    [Fact]
    public void ADeclaredSettlementRateIsStillReadAsANumberNotASuggestion()
    {
        var sale = JsonSerializer.Deserialize<CreateSalesInvoiceDto>("""
            {"clientName":"زبونٌ","paymentStatus":"Paid","currency":"USD","exchangeRate":4700,
             "settlementCurrency":"SYP","settlementRate":4850.25,
             "items":[{"productId":7,"quantity":1,"unitPrice":120}]}
            """, Pipeline);

        Assert.Equal(4850.25m, sale.SettlementRate);
        Assert.Equal(4700m, sale.ExchangeRate);
    }
}
