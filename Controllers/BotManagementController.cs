using System.Security.Cryptography;
using System.Text;
using EcommerceBackend.Application.DTOs.Analytics;
using EcommerceBackend.Application.DTOs.Finance;
using EcommerceBackend.Application.DTOs.Products;
using EcommerceBackend.Application.DTOs.Referrals;
using EcommerceBackend.Application.Interfaces;
using EcommerceBackend.Domain.Enums;
using EcommerceBackend.Middleware;
using Microsoft.AspNetCore.Mvc;

namespace EcommerceBackend.Controllers;

/// <summary>
/// Захищений API адмінського Telegram-бота (за заголовком X-Bot-Secret) для швидкого керування складом і цінами за SKU,
/// перегляду зведень аналітики/каси, фіксації витрат на рекламу, промокодів та заявок на виплату рефералам.
/// </summary>
[ApiController]
[Route("api/bot")]
[Produces("application/json")]
public sealed class BotManagementController(
    IProductService productService,
    IAnalyticsService analyticsService,
    IFinanceService financeService,
    IReferralService referralService,
    IConfiguration configuration) : ControllerBase
{
    /// <summary>Отримати картку товару за його артикулом SKU (наприклад, JD-0634) разом із дроп-ціною, маржею та залишком.</summary>
    [HttpGet("products/{sku}")]
    [ProducesResponseType(typeof(BotProductSearchItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BotProductSearchItemDto>> GetProductBySku(
        string sku,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var product = await productService.GetBySkuAsync(sku, cancellationToken);
        return product is null ? NotFound() : Ok(MapToBotProduct(product));
    }

    /// <summary>Список активних товарів із низьким залишком на складі (за замовчуванням &lt;= 5 шт.).</summary>
    [HttpGet("products/low-stock")]
    [ProducesResponseType(typeof(IReadOnlyList<LowStockProductDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<IReadOnlyList<LowStockProductDto>>> GetLowStock(
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        [FromQuery] int threshold = 5,
        CancellationToken cancellationToken = default)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var items = await analyticsService.GetLowStockAsync(threshold, cancellationToken);
        return Ok(items);
    }

    /// <summary>Швидка зміна залишку на складі за артикулом SKU (наприклад, PATCH /api/bot/products/JD-0096/stock {"stock": 0}).</summary>
    [HttpPatch("products/{sku}/stock")]
    [ProducesResponseType(typeof(BotProductSearchItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BotProductSearchItemDto>> UpdateStockBySku(
        string sku,
        [FromBody] UpdateStockDto request,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var product = await productService.GetBySkuAsync(sku, cancellationToken);
        if (product is null)
        {
            return NotFound();
        }

        var newStock = request.GetStock();
        var updated = await productService.UpdateStockAsync(product.Id, newStock, cancellationToken);
        if (!updated)
        {
            return NotFound();
        }

        product.Stock = newStock;
        return Ok(MapToBotProduct(product));
    }

    /// <summary>Швидке увімкнення або вимкнення товару на вітрині за артикулом SKU.</summary>
    [HttpPatch("products/{sku}/status")]
    [ProducesResponseType(typeof(BotProductSearchItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BotProductSearchItemDto>> UpdateProductStatusBySku(
        string sku,
        [FromBody] UpdateProductStatusDto request,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var product = await productService.GetBySkuAsync(sku, cancellationToken);
        if (product is null)
        {
            return NotFound();
        }

        var updated = await productService.UpdateStatusAsync(product.Id, request.IsActive, cancellationToken);
        return updated is null ? NotFound() : Ok(MapToBotProduct(updated));
    }

    /// <summary>Швидке оновлення ціни продажу, дроп-ціни або старої ціни за артикулом SKU (будь-яке поле опціональне).</summary>
    [HttpPatch("products/{sku}/prices")]
    [ProducesResponseType(typeof(BotProductSearchItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BotProductSearchItemDto>> UpdateProductPricesBySku(
        string sku,
        [FromBody] UpdateProductPricesDto request,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var product = await productService.GetBySkuAsync(sku, cancellationToken);
        if (product is null)
        {
            return NotFound();
        }

        var updated = await productService.UpdatePricesAsync(product.Id, request, cancellationToken);
        return updated is null ? NotFound() : Ok(MapToBotProduct(updated));
    }

    /// <summary>KPI-зведення продажів, маржі та замовлень за період (today, yesterday, 7d, 30d, season).</summary>
    [HttpGet("analytics/summary")]
    [ProducesResponseType(typeof(AnalyticsSummaryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AnalyticsSummaryResponse>> GetAnalyticsSummary(
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        [FromQuery] string? period = "today",
        CancellationToken cancellationToken = default)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var summary = await analyticsService.GetSummaryAsync(period, cancellationToken);
        return Ok(summary);
    }

    /// <summary>Топ продаваних товарів з виручкою, маржею та поточним залишком.</summary>
    [HttpGet("analytics/top-products")]
    [ProducesResponseType(typeof(IReadOnlyList<TopProductDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<IReadOnlyList<TopProductDto>>> GetTopProducts(
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        [FromQuery] int limit = 10,
        CancellationToken cancellationToken = default)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var items = await analyticsService.GetTopProductsAsync(limit, cancellationToken);
        return Ok(items);
    }

    /// <summary>Зведення по фінансах, чистому прибутку за вирахуванням реклами, фонду та партнерським часткам.</summary>
    [HttpGet("finance/summary")]
    [ProducesResponseType(typeof(PartnersSummaryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<PartnersSummaryResponse>> GetFinanceSummary(
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken = default)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var summary = await financeService.GetPartnersSummaryAsync(cancellationToken);
        return Ok(summary);
    }

    /// <summary>Швидке додавання витрати на рекламу з Telegram-бота.</summary>
    [HttpPost("finance/ad-spend")]
    [ProducesResponseType(typeof(AdSpendResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AdSpendResponse>> AddAdSpend(
        [FromBody] CreateAdSpendRequest request,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken = default)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var created = await financeService.AddAdSpendAsync(request, adminId: null, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    /// <summary>Список усіх промокодів для Telegram-бота.</summary>
    [HttpGet("promos")]
    [ProducesResponseType(typeof(IReadOnlyList<PromoCodeResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<IReadOnlyList<PromoCodeResponse>>> GetPromoCodes(
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken = default)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var promos = await referralService.GetAllPromoCodesAsync(cancellationToken);
        return Ok(promos);
    }

    /// <summary>Створення нового промокоду із Telegram-бота.</summary>
    [HttpPost("promos")]
    [ProducesResponseType(typeof(PromoCodeResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PromoCodeResponse>> CreatePromoCode(
        [FromBody] CreatePromoCodeRequest request,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken = default)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var created = await referralService.CreatePromoCodeAsync(request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    /// <summary>Деактивація промокоду за його UUID або текстовим кодом (наприклад, NY2027).</summary>
    [HttpDelete("promos/{codeOrId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeactivatePromoCode(
        string codeOrId,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken = default)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        Guid targetId;
        if (!Guid.TryParse(codeOrId, out targetId))
        {
            var promos = await referralService.GetAllPromoCodesAsync(cancellationToken);
            var matched = promos.FirstOrDefault(p => string.Equals(p.Code, codeOrId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (matched is null)
            {
                return NotFound();
            }

            targetId = matched.Id;
        }

        var deactivated = await referralService.DeactivatePromoCodeAsync(targetId, cancellationToken);
        return deactivated ? NoContent() : NotFound();
    }

    /// <summary>Список заявок рефералів на виплату (за замовчуванням усі або фільтр ?status=Pending).</summary>
    [HttpGet("payouts")]
    [ProducesResponseType(typeof(IReadOnlyList<AdminPayoutResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<IReadOnlyList<AdminPayoutResponse>>> GetPayoutRequests(
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        [FromQuery] PayoutRequestStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var payouts = await referralService.GetAllPayoutRequestsAsync(status, cancellationToken);
        return Ok(payouts);
    }

    /// <summary>Підтвердження або відхилення заявки реферала на виплату із Telegram-бота.</summary>
    [HttpPatch("payouts/{id:guid}/status")]
    [ProducesResponseType(typeof(AdminPayoutResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminPayoutResponse>> ProcessPayoutRequest(
        Guid id,
        [FromBody] UpdatePayoutStatusRequest request,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken = default)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var updated = await referralService.ProcessPayoutRequestAsync(id, request, cancellationToken);
        return Ok(updated);
    }

    private static BotProductSearchItemDto MapToBotProduct(ProductDto p) =>
        new(
            p.Id,
            p.Sku,
            p.Name,
            p.Price,
            p.DropPrice,
            p.Price - p.DropPrice,
            p.Stock,
            p.IsActive);

    private bool IsAuthorized(string? providedSecret)
    {
        var expectedSecret = configuration["Telegram:BotSecret"]
            ?? configuration["TELEGRAM_BOT_SECRET"];

        if (string.IsNullOrWhiteSpace(expectedSecret) || string.IsNullOrEmpty(providedSecret))
        {
            return false;
        }

        var providedBytes = Encoding.UTF8.GetBytes(providedSecret);
        var expectedBytes = Encoding.UTF8.GetBytes(expectedSecret);
        return CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }
}
