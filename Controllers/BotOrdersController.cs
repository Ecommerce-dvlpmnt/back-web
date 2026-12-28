using System.Security.Cryptography;
using System.Text;
using EcommerceBackend.Application.DTOs.Orders;
using EcommerceBackend.Application.DTOs.Products;
using EcommerceBackend.Application.Interfaces;
using EcommerceBackend.Domain.Enums;
using EcommerceBackend.Middleware;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace EcommerceBackend.Controllers;

/// <summary>
/// Захищений API керування та часткового редагування замовлень для адмінського Telegram-бота (за заголовком X-Bot-Secret).
/// Використовує ту саму транзакційну логіку складу, промокодів, маржі та історії змін, що й веб-адмінка.
/// </summary>
[ApiController]
[Route("api/bot/orders")]
[Produces("application/json")]
public sealed class BotOrdersController(
    IOrderService orderService,
    IConfiguration configuration) : ControllerBase
{
    /// <summary>Список та пошук замовлень для Telegram-бота (фільтр за статусом, датами або пошук за номером/телефоном/ПІБ/містом).</summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedOrderListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<PagedOrderListResponse>> GetAll(
        [FromQuery] OrderListQuery query,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var response = await orderService.GetAllAsync(query, cancellationToken);
        return Ok(response);
    }

    /// <summary>Отримати повні деталі замовлення (включно з артикулами SKU, дроп-цінами та історією) за коротким номером #OrderNumber.</summary>
    [HttpGet("{orderNumber:int}")]
    [ProducesResponseType(typeof(AdminOrderDetailResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminOrderDetailResponse>> GetByNumber(
        int orderNumber,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var order = await orderService.GetAdminOrderDetailByNumberAsync(orderNumber, cancellationToken);
        return order is null ? NotFound() : Ok(order);
    }

    /// <summary>Отримати повні деталі замовлення за його внутрішнім UUID.</summary>
    [HttpGet("by-id/{id:guid}")]
    [ProducesResponseType(typeof(AdminOrderDetailResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminOrderDetailResponse>> GetById(
        Guid id,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var order = await orderService.GetAdminOrderDetailAsync(id, cancellationToken);
        return order is null ? NotFound() : Ok(order);
    }

    /// <summary>
    /// Часткове редагування замовлення або заміна товарів із Telegram-бота за коротким номером #OrderNumber.
    /// Підтримує точкові операції itemOperations ("replace", "add", "set", "remove") за SKU (наприклад, "JD-0634") або ProductId,
    /// а також оновлення відділення НП, телефону, ПІБ чи способу оплати.
    /// </summary>
    [HttpPatch("{orderNumber:int}")]
    [ProducesResponseType(typeof(AdminOrderDetailResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(StockConflictResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminOrderDetailResponse>> PatchByNumber(
        int orderNumber,
        [FromBody] PatchOrderRequest request,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var updated = await orderService.PatchOrderByNumberAsync(
            orderNumber,
            request,
            adminId: null,
            actorLabel: "Telegram-бот",
            cancellationToken);

        return Ok(updated);
    }

    /// <summary>Часткове редагування замовлення або заміна товарів із Telegram-бота за UUID замовлення.</summary>
    [HttpPatch("by-id/{id:guid}")]
    [ProducesResponseType(typeof(AdminOrderDetailResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(StockConflictResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdminOrderDetailResponse>> PatchById(
        Guid id,
        [FromBody] PatchOrderRequest request,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var updated = await orderService.PatchOrderAsync(
            id,
            request,
            adminId: null,
            actorLabel: "Telegram-бот",
            cancellationToken);

        return Ok(updated);
    }

    /// <summary>Швидка зміна статусу замовлення із Telegram-бота за номером #OrderNumber.</summary>
    [HttpPatch("{orderNumber:int}/status")]
    [ProducesResponseType(typeof(OrderResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(StockConflictResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<OrderResponse>> UpdateStatusByNumber(
        int orderNumber,
        [FromBody] UpdateOrderStatusRequest request,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var updated = await orderService.UpdateStatusByNumberAsync(orderNumber, request, adminId: null, cancellationToken);
        return Ok(updated);
    }

    /// <summary>Оновити внутрішній коментар адміна (ТТН / примітку менеджера) за коротким номером замовлення #OrderNumber.</summary>
    [HttpPatch("{orderNumber:int}/comment")]
    [ProducesResponseType(typeof(AdminOrderDetailResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminOrderDetailResponse>> UpdateCommentByNumber(
        int orderNumber,
        [FromBody] UpdateOrderCommentRequest request,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var detail = await orderService.GetAdminOrderDetailByNumberAsync(orderNumber, cancellationToken);
        if (detail is null)
        {
            return NotFound();
        }

        var updated = await orderService.UpdateCommentAsync(detail.Id, request.GetComment(), cancellationToken);
        return updated is null ? NotFound() : Ok(updated);
    }

    /// <summary>Підтвердити оплату замовлення (наприклад, після надходження на IBAN ФОП або післяплати) за коротким номером #OrderNumber.</summary>
    [HttpPost("{orderNumber:int}/confirm-payment")]
    [ProducesResponseType(typeof(OrderPaymentConfirmationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<OrderPaymentConfirmationResponse>> ConfirmPaymentByNumber(
        int orderNumber,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ConfirmOrderPaymentRequest? request,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var detail = await orderService.GetAdminOrderDetailByNumberAsync(orderNumber, cancellationToken);
        if (detail is null)
        {
            return NotFound();
        }

        var confirmation = await orderService.ConfirmPaymentAsync(detail.Id, request, adminId: null, cancellationToken);
        return Ok(confirmation);
    }

    /// <summary>
    /// Згенерувати свіже посилання на онлайн-оплату Monobank (pageUrl) для замовлення #OrderNumber
    /// (зручно після заміни товарів у замовленні або перемикання з післяплати на картку при switchToOnline=true).
    /// </summary>
    [HttpPost("{orderNumber:int}/payment-link")]
    [ProducesResponseType(typeof(MonobankInvoiceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MonobankInvoiceResponse>> CreatePaymentLinkByNumber(
        int orderNumber,
        [FromServices] IMonobankService monobankService,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        [FromQuery] bool switchToOnline = true,
        CancellationToken cancellationToken = default)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var detail = await orderService.GetAdminOrderDetailByNumberAsync(orderNumber, cancellationToken);
        if (detail is null)
        {
            return NotFound();
        }

        if (switchToOnline && detail.PaymentMethod != PaymentMethod.Online && detail.PaymentStatus != PaymentStatus.Paid)
        {
            detail = await orderService.PatchOrderAsync(
                detail.Id,
                new PatchOrderRequest
                {
                    PaymentMethod = PaymentMethod.Online,
                    Comment = "Спосіб оплати змінено на Онлайн (Monobank) для відправки посилання на оплату"
                },
                adminId: null,
                actorLabel: "Telegram-бот",
                cancellationToken);
        }

        var invoice = await monobankService.CreateInvoiceForOrderAsync(detail.PublicId, cancellationToken);
        return Ok(invoice);
    }

    /// <summary>
    /// Швидкий пошук товарів за SKU або назвою для Telegram-бота (при підборі заміни позицій у замовленні).
    /// Повертає актуальний залишок, ціну продажу, дроп-ціну та маржу.
    /// </summary>
    [HttpGet("/api/bot/products/search")]
    [ProducesResponseType(typeof(IReadOnlyList<BotProductSearchItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<IReadOnlyList<BotProductSearchItemDto>>> SearchProducts(
        [FromServices] IProductService productService,
        [FromQuery] string? q,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret,
        [FromQuery] int limit = 15,
        [FromQuery] bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        if (!IsAuthorized(botSecret))
        {
            return Unauthorized();
        }

        var take = Math.Clamp(limit, 1, 50);
        var paged = await productService.GetAllAsync(
            new ProductQueryParameters
            {
                Search = q,
                OnlyActive = includeInactive ? null : true,
                PageNumber = 1,
                PageSize = take,
                Summary = true
            },
            cancellationToken);

        var items = paged.Items
            .OrderByDescending(p => p.Stock > 0)
            .ThenBy(p => p.Sku)
            .Select(p => new BotProductSearchItemDto(
                p.Id,
                p.Sku,
                p.Name,
                p.Price,
                p.DropPrice,
                p.Price - p.DropPrice,
                p.Stock,
                p.IsActive))
            .ToList();

        return Ok(items);
    }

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

public sealed record BotProductSearchItemDto(
    Guid Id,
    string Sku,
    string Name,
    decimal Price,
    decimal DropPrice,
    decimal Margin,
    int Stock,
    bool IsActive);
