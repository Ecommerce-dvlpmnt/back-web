using EcommerceBackend.Application.DTOs.Orders;
using Xunit;

namespace EcommerceBackend.Tests;

public sealed class MonobankFiscalDiscountsCalculationTests
{
    [Fact]
    public void CalculateAmount_WithoutDiscounts_MatchesSumOfTotals()
    {
        // Приклад 1 з ТЗ: Латте 2шт (6000 коп) + Круасан 1шт (4500 коп) = 12000 + 4500 = 16500 (amount)
        var items = new List<MonobankFiscalItemDto>
        {
            new() { Name = "Кава Латте 300мл", Qty = 2, Sum = 6000, Total = 12000, Tax = [1] },
            new() { Name = "Круасан з шоколадом", Qty = 1, Sum = 4500, Total = 4500, Tax = [1] }
        };

        var amount = CalculateInvoiceAmount(items, null);
        Assert.Equal(16500, amount);
    }

    [Fact]
    public void CalculateAmount_WithCartPercentDiscount_CalculatesCorrectly()
    {
        // Приклад 2 з ТЗ: Total = 16500, знижка 10% = 1650, amount = 14850
        var items = new List<MonobankFiscalItemDto>
        {
            new() { Name = "Кава Латте 300мл", Qty = 2, Sum = 6000, Total = 12000, Tax = [1] },
            new() { Name = "Круасан з шоколадом", Qty = 1, Sum = 4500, Total = 4500, Tax = [1] }
        };

        var discounts = new List<MonobankDiscountDto>
        {
            new() { Type = "discount", Mode = "percent", Value = 10 }
        };

        var amount = CalculateInvoiceAmount(items, discounts);
        Assert.Equal(14850, amount);
    }

    [Fact]
    public void CalculateAmount_WithDeliveryExtraFee_CalculatesCorrectly()
    {
        // Приклад 3 з ТЗ: Total = 16500, extra (доставка) = 5000 (50 грн), amount = 21500
        var items = new List<MonobankFiscalItemDto>
        {
            new() { Name = "Кава Латте 300мл", Qty = 2, Sum = 6000, Total = 12000, Tax = [1] },
            new() { Name = "Круасан з шоколадом", Qty = 1, Sum = 4500, Total = 4500, Tax = [1] }
        };

        var extras = new List<MonobankDiscountDto>
        {
            new() { Type = "extra", Mode = "value", Value = 5000 }
        };

        var amount = CalculateInvoiceAmount(items, extras);
        Assert.Equal(21500, amount);
    }

    [Fact]
    public void CalculateAmount_WithItemLevelDiscount_CalculatesCorrectly()
    {
        // Знижка 5 грн (500 коп) на конкретний товар
        var items = new List<MonobankFiscalItemDto>
        {
            new()
            {
                Name = "Кава Латте 300мл",
                Qty = 1,
                Sum = 6000,
                Total = 6000,
                Tax = [1],
                Discounts = [new MonobankDiscountDto { Type = "discount", Mode = "value", Value = 500 }]
            }
        };

        var amount = CalculateInvoiceAmount(items, null);
        Assert.Equal(5500, amount);
    }

    [Fact]
    public void AlignBasketItemsToTotal_DistributesPromoDiscount_ExactToKopeck()
    {
        // Товар 1: 3 шт * 59.00 грн (5900 коп) = 17700 коп
        // Товар 2: 1 шт * 1099.00 грн (109900 коп) = 109900 коп
        // Разом 127600 коп. Промокод -5% -> 121220 коп.
        var items = new List<MonobankFiscalItemDto>
        {
            new() { Name = "Кулі", Qty = 3, Sum = 5900, Total = 17700, Tax = [0] },
            new() { Name = "Ялинка", Qty = 1, Sum = 109900, Total = 109900, Tax = [0] }
        };

        var aligned = EcommerceBackend.Application.Services.MonobankService.AlignBasketItemsToTotal(items, 121220);

        Assert.Equal(121220, aligned.Sum(i => i.Total));
        foreach (var line in aligned)
        {
            Assert.Equal((long)Math.Round(line.Qty * line.Sum, MidpointRounding.AwayFromZero), line.Total);
            Assert.True(line.Sum > 0);
        }
    }

    [Fact]
    public void AlignBasketItemsToTotal_SplitsRowWhenQuantityDoesNotDivideEvenly()
    {
        // 3 шт по 100.00 грн = 30000 коп. Промокод -10% + округлення -> цільова сума 10001 коп (не ділиться на 3)
        var items = new List<MonobankFiscalItemDto>
        {
            new() { Name = "Товар", Qty = 3, Sum = 10000, Total = 30000, Tax = [0] }
        };

        var aligned = EcommerceBackend.Application.Services.MonobankService.AlignBasketItemsToTotal(items, 10001);

        Assert.Equal(10001, aligned.Sum(i => i.Total));
        Assert.Equal(3, aligned.Sum(i => (long)i.Qty));
        foreach (var line in aligned)
        {
            Assert.Equal((long)Math.Round(line.Qty * line.Sum, MidpointRounding.AwayFromZero), line.Total);
        }
    }

    private static long CalculateInvoiceAmount(
        IReadOnlyList<MonobankFiscalItemDto> basket,
        IReadOnlyList<MonobankDiscountDto>? cartDiscounts)
    {
        long subtotal = 0;
        foreach (var item in basket)
        {
            long lineTotal = item.Total > 0 ? item.Total : (long)Math.Round(item.Qty * item.Sum, MidpointRounding.AwayFromZero);
            long itemFinal = lineTotal;

            if (item.Discounts != null)
            {
                foreach (var d in item.Discounts)
                {
                    bool isDiscount = d.Type.Equals("discount", StringComparison.OrdinalIgnoreCase);
                    bool isPercent = d.Mode.Equals("percent", StringComparison.OrdinalIgnoreCase);

                    long diff = isPercent
                        ? (long)Math.Round(lineTotal * (d.Value / 100m), MidpointRounding.AwayFromZero)
                        : (long)d.Value;

                    itemFinal = isDiscount ? (itemFinal - diff) : (itemFinal + diff);
                }
            }

            subtotal += itemFinal;
        }

        long finalAmount = subtotal;
        if (cartDiscounts != null)
        {
            foreach (var d in cartDiscounts)
            {
                bool isDiscount = d.Type.Equals("discount", StringComparison.OrdinalIgnoreCase);
                bool isPercent = d.Mode.Equals("percent", StringComparison.OrdinalIgnoreCase);

                long diff = isPercent
                    ? (long)Math.Round(subtotal * (d.Value / 100m), MidpointRounding.AwayFromZero)
                    : (long)d.Value;

                finalAmount = isDiscount ? (finalAmount - diff) : (finalAmount + diff);
            }
        }

        return Math.Max(100, finalAmount);
    }
}
