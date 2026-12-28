using EcommerceBackend.Application.DTOs.Orders;
using EcommerceBackend.Application.Exceptions;
using EcommerceBackend.Application.Interfaces;
using EcommerceBackend.Middleware;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EcommerceBackend.Controllers;

[ApiController]
[Route("api/orders")]
[Produces("application/json")]
public sealed class OrdersController(IOrderService orderService) : ControllerBase
{
    /// <summary>Оформити замовлення з кошика (публічний ендпоінт вітрини).</summary>
    [HttpPost]
    [EnableRateLimiting("order-limit")]
    [ProducesResponseType(typeof(OrderResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(StockConflictResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<OrderResponse>> Create(
        [FromBody] CreateOrderRequest request,
        CancellationToken cancellationToken)
    {
        var order = await orderService.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetByPublicId), new { publicId = order.PublicId }, order);
    }

    /// <summary>Отримати замовлення за публічним кодом (для сторінки "Дякуємо за замовлення" на вітрині; чутливі контактні дані маскуються).</summary>
    [HttpGet("by-public-id/{publicId}")]
    [EnableRateLimiting("public-read-limit")]
    [ProducesResponseType(typeof(OrderResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<OrderResponse>> GetByPublicId(
        string publicId,
        CancellationToken cancellationToken)
    {
        var order = await orderService.GetByPublicIdAsync(publicId, cancellationToken);
        return order is null ? NotFound() : Ok(MaskPublicOrderPii(order));
    }

    /// <summary>Скасувати гостьове замовлення за публічним кодом (лише статус New і не оплачене).</summary>
    [HttpPost("by-public-id/{publicId}/cancel")]
    [EnableRateLimiting("order-limit")]
    [ProducesResponseType(typeof(OrderResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<OrderResponse>> CancelByPublicId(
        string publicId,
        CancellationToken cancellationToken)
    {
        var order = await orderService.CancelByPublicIdAsync(publicId, cancellationToken);
        return Ok(MaskPublicOrderPii(order));
    }

    public static OrderResponse MaskPublicOrderPii(OrderResponse order)
    {
        var maskedLastName = string.IsNullOrWhiteSpace(order.CustomerLastName)
            ? string.Empty
            : $"{order.CustomerLastName.Trim()[0]}.";
        var maskedFullName = string.IsNullOrWhiteSpace(maskedLastName)
            ? order.CustomerFirstName
            : $"{order.CustomerFirstName} {maskedLastName}";

        return order with
        {
            CustomerLastName = maskedLastName,
            CustomerFullName = maskedFullName,
            CustomerPhone = MaskPhone(order.CustomerPhone),
            CustomerEmail = MaskEmail(order.CustomerEmail)
        };
    }

    private static string MaskPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
            return string.Empty;

        var trimmed = phone.Trim();
        if (trimmed.Length <= 6)
            return "***";

        return $"{trimmed[..4]}***** {trimmed[^3..]}";
    }

    private static string? MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
            return null;

        var atIdx = email.IndexOf('@');
        if (atIdx <= 0 || atIdx == email.Length - 1)
            return "***";

        var prefix = email[0];
        var domain = email[atIdx..];
        return $"{prefix}***{domain}";
    }
}
