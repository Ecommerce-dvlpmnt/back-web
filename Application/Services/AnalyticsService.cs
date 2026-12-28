using EcommerceBackend.Application.DTOs.Analytics;
using EcommerceBackend.Data;
using EcommerceBackend.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EcommerceBackend.Application.Services;

public sealed class AnalyticsService(AppDbContext dbContext) : Interfaces.IAnalyticsService
{
    private static readonly TimeZoneInfo KyivTimeZone = ResolveKyivTimeZone();
    private static readonly OrderStatus[] ExcludedStatuses =
    [
        OrderStatus.Cancelled,
        OrderStatus.Refused,
        OrderStatus.Returned
    ];

    public async Task<AnalyticsSummaryResponse> GetSummaryAsync(string? period, CancellationToken cancellationToken = default)
    {
        var (currentStart, currentEnd, prevStart, prevEnd) = ResolvePeriodDates(period);

        // Fetch orders for current and previous period
        var allOrders = await dbContext.Orders
            .AsNoTracking()
            .Where(o => o.CreatedAt >= prevStart && o.CreatedAt < currentEnd)
            .Select(o => new
            {
                o.CreatedAt,
                o.OrderStatus,
                o.PaymentStatus,
                o.TotalPrice,
                o.TotalProfit,
                o.ReferralRewardAmount,
                o.ReferralRewardStatus
            })
            .ToListAsync(cancellationToken);

        var currentOrders = allOrders.Where(o => o.CreatedAt >= currentStart && o.CreatedAt < currentEnd).ToList();
        var prevOrders = allOrders.Where(o => o.CreatedAt >= prevStart && o.CreatedAt < prevEnd).ToList();

        // Valid orders (exclude cancelled/returned)
        var validCurrent = currentOrders.Where(o => !ExcludedStatuses.Contains(o.OrderStatus)).ToList();
        var validPrev = prevOrders.Where(o => !ExcludedStatuses.Contains(o.OrderStatus)).ToList();

        // 1. Revenue
        var currentRevenue = Math.Round(validCurrent.Sum(o => o.TotalPrice), 2);
        var prevRevenue = Math.Round(validPrev.Sum(o => o.TotalPrice), 2);
        var revenueGrowth = CalculateGrowth(currentRevenue, prevRevenue);

        // 2. Net profit (minus referral commissions)
        var currentProfit = Math.Max(0m, Math.Round(validCurrent.Sum(o =>
            o.TotalProfit - (o.ReferralRewardStatus is ReferralRewardStatus.Pending or ReferralRewardStatus.Paid ? o.ReferralRewardAmount : 0m)), 2));
        var prevProfit = Math.Max(0m, Math.Round(validPrev.Sum(o =>
            o.TotalProfit - (o.ReferralRewardStatus is ReferralRewardStatus.Pending or ReferralRewardStatus.Paid ? o.ReferralRewardAmount : 0m)), 2));
        var profitGrowth = CalculateGrowth(currentProfit, prevProfit);

        // 3. Orders count & average check
        var currentCount = validCurrent.Count;
        var prevCount = validPrev.Count;
        var ordersGrowth = CalculateGrowth(currentCount, prevCount);
        var avgCheck = currentCount > 0 ? Math.Round(currentRevenue / currentCount, 2) : 0m;

        // 4. Conversion / paid rate
        var totalOrders = currentOrders.Count;
        var paidCount = currentOrders.Count(o => o.PaymentStatus == PaymentStatus.Paid || o.OrderStatus == OrderStatus.Delivered);
        var paidRate = totalOrders > 0 ? Math.Round((decimal)paidCount / totalOrders * 100m, 1) : 0m;

        return new AnalyticsSummaryResponse(
            Revenue: new MetricWithGrowthDto(currentRevenue, prevRevenue, revenueGrowth),
            NetProfit: new MetricWithGrowthDto(currentProfit, prevProfit, profitGrowth),
            Orders: new OrdersMetricDto(currentCount, prevCount, ordersGrowth, avgCheck),
            Conversion: new ConversionMetricDto(paidRate));
    }

    public async Task<SalesChartResponse> GetSalesChartAsync(string? period, string? interval, CancellationToken cancellationToken = default)
    {
        var normalizedPeriod = period?.Trim().ToLowerInvariant();
        var isYesterdayOnly = normalizedPeriod == "yesterday";
        var days = normalizedPeriod switch
        {
            "today" or "1d" or "yesterday" => 1,
            "30d" => 30,
            "season" => 90,
            _ => 7 // default 7d
        };

        var kyivToday = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, KyivTimeZone).Date;
        var startLocalDay = isYesterdayOnly ? kyivToday.AddDays(-1) : kyivToday.AddDays(-(days - 1));
        var startUtc = ToKyivUtc(startLocalDay);
        var endUtc = ToKyivUtc(startLocalDay.AddDays(days));

        var orders = await dbContext.Orders
            .AsNoTracking()
            .Where(o => o.CreatedAt >= startUtc && o.CreatedAt < endUtc && !ExcludedStatuses.Contains(o.OrderStatus))
            .Select(o => new
            {
                o.CreatedAt,
                o.TotalPrice,
                o.TotalProfit,
                o.ReferralRewardAmount,
                o.ReferralRewardStatus
            })
            .ToListAsync(cancellationToken);

        var points = new List<SalesChartPointDto>(days);

        for (var i = 0; i < days; i++)
        {
            var localDay = startLocalDay.AddDays(i);
            var dayStartUtc = ToKyivUtc(localDay);
            var nextDayUtc = ToKyivUtc(localDay.AddDays(1));

            var dayOrders = orders.Where(o => o.CreatedAt >= dayStartUtc && o.CreatedAt < nextDayUtc).ToList();

            points.Add(new SalesChartPointDto(
                Date: localDay.ToString("yyyy-MM-dd"),
                OrdersCount: dayOrders.Count,
                Revenue: Math.Round(dayOrders.Sum(o => o.TotalPrice), 2),
                Profit: Math.Max(0m, Math.Round(dayOrders.Sum(o =>
                    o.TotalProfit - (o.ReferralRewardStatus is ReferralRewardStatus.Pending or ReferralRewardStatus.Paid ? o.ReferralRewardAmount : 0m)), 2))));
        }

        return new SalesChartResponse(points);
    }

    public async Task<OrdersBreakdownResponse> GetOrdersBreakdownAsync(CancellationToken cancellationToken = default)
    {
        var statusGroups = await dbContext.Orders
            .AsNoTracking()
            .GroupBy(o => o.OrderStatus)
            .Select(g => new
            {
                Status = g.Key,
                Count = g.Count(),
                TotalAmount = g.Sum(o => o.TotalPrice)
            })
            .ToDictionaryAsync(x => x.Status, cancellationToken);

        var paymentGroups = await dbContext.Orders
            .AsNoTracking()
            .GroupBy(o => o.PaymentMethod)
            .Select(g => new
            {
                Method = g.Key,
                Count = g.Count()
            })
            .ToDictionaryAsync(x => x.Method, cancellationToken);

        var totalOrders = statusGroups.Values.Sum(x => x.Count);

        // Status breakdown
        var statusOrder = new[]
        {
            OrderStatus.New,
            OrderStatus.Confirmed,
            OrderStatus.Packed,
            OrderStatus.Shipped,
            OrderStatus.Delivered,
            OrderStatus.Cancelled,
            OrderStatus.Refused,
            OrderStatus.Returned
        };

        var byStatus = new List<StatusBreakdownItemDto>(statusOrder.Length);
        foreach (var status in statusOrder)
        {
            var count = statusGroups.TryGetValue(status, out var sg) ? sg.Count : 0;
            var amount = statusGroups.TryGetValue(status, out var sga) ? Math.Round(sga.TotalAmount, 2) : 0m;

            byStatus.Add(new StatusBreakdownItemDto(
                Status: status.ToString().ToLowerInvariant(),
                Label: GetStatusLabel(status),
                Count: count,
                TotalAmount: amount));
        }

        // Payment method breakdown
        var byPaymentMethod = new List<PaymentMethodBreakdownItemDto>();
        foreach (var method in Enum.GetValues<PaymentMethod>())
        {
            var count = paymentGroups.TryGetValue(method, out var pg) ? pg.Count : 0;
            var percent = totalOrders > 0 ? Math.Round((decimal)count / totalOrders * 100m, 2) : 0m;

            byPaymentMethod.Add(new PaymentMethodBreakdownItemDto(
                Method: method.ToString().ToLowerInvariant(),
                Label: GetPaymentMethodLabel(method),
                Count: count,
                Percent: percent));
        }

        return new OrdersBreakdownResponse(byStatus, byPaymentMethod);
    }

    public async Task<IReadOnlyList<TopProductDto>> GetTopProductsAsync(int limit = 5, CancellationToken cancellationToken = default)
    {
        var take = limit <= 0 ? 5 : (limit > 50 ? 50 : limit);

        var topAggregates = await dbContext.OrderItems
            .AsNoTracking()
            .Where(i => !ExcludedStatuses.Contains(i.Order.OrderStatus))
            .GroupBy(i => i.ProductId)
            .Select(g => new
            {
                ProductId = g.Key,
                Name = g.Max(i => i.ProductNameSnapshot) ?? "N/A",
                SalesCount = g.Sum(i => i.Quantity),
                Revenue = g.Sum(i => (i.Order.TotalPrice + i.Order.DiscountAmount) > 0m
                    ? (i.UnitPrice * i.Quantity) * i.Order.TotalPrice / (i.Order.TotalPrice + i.Order.DiscountAmount)
                    : i.UnitPrice * i.Quantity),
                Profit = g.Sum(i => ((i.Order.TotalPrice + i.Order.DiscountAmount) > 0m
                    ? (i.UnitPrice * i.Quantity) * i.Order.TotalPrice / (i.Order.TotalPrice + i.Order.DiscountAmount)
                    : i.UnitPrice * i.Quantity) - (i.UnitDropPrice * i.Quantity))
            })
            .OrderByDescending(x => x.Revenue)
            .Take(take)
            .ToListAsync(cancellationToken);

        if (topAggregates.Count == 0)
        {
            return Array.Empty<TopProductDto>();
        }

        var productIds = topAggregates.Select(x => x.ProductId).Distinct().ToArray();
        var products = await dbContext.Products
            .AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.Sku,
                p.Stock
            })
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        return topAggregates.Select(x =>
        {
            products.TryGetValue(x.ProductId, out var product);
            return new TopProductDto(
                ProductId: x.ProductId,
                Name: product?.Name ?? x.Name,
                Sku: product?.Sku ?? "N/A",
                SalesCount: x.SalesCount,
                Revenue: Math.Round(x.Revenue, 2),
                Profit: Math.Round(x.Profit, 2),
                CurrentStock: product?.Stock ?? 0);
        }).ToList();
    }

    public async Task<IReadOnlyList<LowStockProductDto>> GetLowStockAsync(int threshold = 5, CancellationToken cancellationToken = default)
    {
        var targetThreshold = threshold < 0 ? 5 : threshold;

        var items = await dbContext.Products
            .AsNoTracking()
            .Where(p => p.IsActive && p.Stock <= targetThreshold)
            .OrderBy(p => p.Stock)
            .ThenBy(p => p.Name)
            .Take(50)
            .Select(p => new LowStockProductDto(
                p.Id,
                p.Name,
                p.Sku,
                p.Stock,
                p.Supplier != null ? p.Supplier.Name : null))
            .ToListAsync(cancellationToken);

        return items;
    }

    private static (DateTime currentStart, DateTime currentEnd, DateTime prevStart, DateTime prevEnd) ResolvePeriodDates(string? period)
    {
        var nowUtc = DateTime.UtcNow;
        var kyivToday = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, KyivTimeZone).Date;
        var todayStartUtc = ToKyivUtc(kyivToday);
        var yesterdayStartUtc = ToKyivUtc(kyivToday.AddDays(-1));
        var twoDaysAgoStartUtc = ToKyivUtc(kyivToday.AddDays(-2));

        return (period?.Trim().ToLowerInvariant()) switch
        {
            "yesterday" => (
                currentStart: yesterdayStartUtc,
                currentEnd: todayStartUtc,
                prevStart: twoDaysAgoStartUtc,
                prevEnd: yesterdayStartUtc),
            "7d" => (
                currentStart: nowUtc.AddDays(-7),
                currentEnd: nowUtc,
                prevStart: nowUtc.AddDays(-14),
                prevEnd: nowUtc.AddDays(-7)),
            "30d" => (
                currentStart: nowUtc.AddDays(-30),
                currentEnd: nowUtc,
                prevStart: nowUtc.AddDays(-60),
                prevEnd: nowUtc.AddDays(-30)),
            "season" => (
                currentStart: nowUtc.AddDays(-90),
                currentEnd: nowUtc,
                prevStart: nowUtc.AddDays(-180),
                prevEnd: nowUtc.AddDays(-90)),
            _ => ( // "today"
                currentStart: todayStartUtc,
                currentEnd: nowUtc,
                prevStart: yesterdayStartUtc,
                prevEnd: todayStartUtc)
        };
    }

    private static DateTime ToKyivUtc(DateTime localDay) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localDay, DateTimeKind.Unspecified), KyivTimeZone);

    private static TimeZoneInfo ResolveKyivTimeZone()
    {
        foreach (var id in new[] { "Europe/Kyiv", "Europe/Kiev", "FLE Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
        }

        return TimeZoneInfo.Utc;
    }

    private static decimal CalculateGrowth(decimal current, decimal previous)
    {
        if (previous == 0m)
            return current > 0m ? 100m : 0m;

        return Math.Round(((current - previous) / previous) * 100m, 2);
    }

    private static string GetStatusLabel(OrderStatus status) => status switch
    {
        OrderStatus.New => "Нові",
        OrderStatus.Confirmed => "Підтверджено",
        OrderStatus.Packed => "Комплектуються",
        OrderStatus.Shipped => "В дорозі (Нова Пошта)",
        OrderStatus.Delivered => "Успішно забрані",
        OrderStatus.Cancelled => "Скасовано",
        OrderStatus.Refused => "Відмова клієнта",
        OrderStatus.Returned => "Повернення",
        _ => status.ToString()
    };

    private static string GetPaymentMethodLabel(PaymentMethod method) => method switch
    {
        PaymentMethod.CashOnDelivery => "Накладений платіж",
        PaymentMethod.Online => "Оплата карткою (Monobank)",
        PaymentMethod.Iban => "Безготівковий переказ (IBAN)",
        _ => method.ToString()
    };
}
