using System.Security.Cryptography;
using System.Text;
using EcommerceBackend.Application.DTOs.NovaPoshta;
using EcommerceBackend.Application.Interfaces;
using EcommerceBackend.Application.Services;
using EcommerceBackend.Middleware;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EcommerceBackend.Controllers;

/// <summary>Довідники Нової Пошти для вибору відділення під час оформлення замовлення.</summary>
[ApiController]
[Route("api/novaposhta")]
[Produces("application/json")]
public sealed class NovaPoshtaController(
    INovaPoshtaClient novaPoshtaClient,
    IConfiguration configuration) : ControllerBase
{
    /// <summary>Пошук міст Нової Пошти за назвою.</summary>
    [HttpGet("cities")]
    [EnableRateLimiting("public-read-limit")]
    [ProducesResponseType(typeof(NovaPoshtaResult<NovaPoshtaCity>), StatusCodes.Status200OK)]
    public async Task<ActionResult<NovaPoshtaResult<NovaPoshtaCity>>> GetCities(
        [FromQuery] string? search,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return Ok(new NovaPoshtaResult<NovaPoshtaCity> { Success = true });
        }

        var result = await novaPoshtaClient.GetCitiesAsync(search, cancellationToken);
        return Ok(result);
    }

    /// <summary>Відділення та поштомати Нової Пошти у вибраному місті (з опціональним пошуком і пагінацією).</summary>
    [HttpGet("warehouses")]
    [EnableRateLimiting("public-read-limit")]
    [ProducesResponseType(typeof(NovaPoshtaResult<NovaPoshtaWarehouse>), StatusCodes.Status200OK)
    ]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<NovaPoshtaResult<NovaPoshtaWarehouse>>> GetWarehouses(
        [FromQuery] string? cityRef,
        [FromQuery] string? search,
        [FromQuery] int? page,
        [FromQuery] int? limit,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(cityRef))
        {
            throw new ArgumentException("Параметр cityRef є обов'язковим.", nameof(cityRef));
        }

        var result = await novaPoshtaClient.GetWarehousesAsync(
            cityRef,
            search,
            page,
            limit,
            cancellationToken);
        return Ok(result);
    }

    /// <summary>Генерація штрихкоду Code 128C (PNG) для 14-значної ТТН Нової Пошти. Доступно адміну (JWT) або Telegram-боту (X-Bot-Secret).</summary>
    [HttpGet("barcode/{ttn}")]
    [Produces("image/png", "application/json")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public IActionResult GetBarcode(
        string ttn,
        [FromQuery] bool includeText = true,
        [FromQuery] int moduleWidth = NovaPoshtaBarcodeGenerator.DefaultModuleWidth,
        [FromQuery] int barHeight = NovaPoshtaBarcodeGenerator.DefaultBarHeight,
        [FromHeader(Name = "X-Bot-Secret")] string? botSecret = null)
    {
        if (!IsBarcodeAuthorized(botSecret))
        {
            return Unauthorized();
        }

        if (!NovaPoshtaBarcodeGenerator.TryNormalizeTtn(ttn, out var normalizedTtn, out var ttnError))
        {
            return BadRequest(new ErrorResponse(
                StatusCodes.Status400BadRequest,
                ttnError,
                HttpContext.TraceIdentifier));
        }

        if (moduleWidth is < NovaPoshtaBarcodeGenerator.MinModuleWidth or > NovaPoshtaBarcodeGenerator.MaxModuleWidth)
        {
            return BadRequest(new ErrorResponse(
                StatusCodes.Status400BadRequest,
                $"Параметр moduleWidth має бути в межах від {NovaPoshtaBarcodeGenerator.MinModuleWidth} до {NovaPoshtaBarcodeGenerator.MaxModuleWidth}.",
                HttpContext.TraceIdentifier));
        }

        if (barHeight is < NovaPoshtaBarcodeGenerator.MinBarHeight or > NovaPoshtaBarcodeGenerator.MaxBarHeight)
        {
            return BadRequest(new ErrorResponse(
                StatusCodes.Status400BadRequest,
                $"Параметр barHeight має бути в межах від {NovaPoshtaBarcodeGenerator.MinBarHeight} до {NovaPoshtaBarcodeGenerator.MaxBarHeight}.",
                HttpContext.TraceIdentifier));
        }

        var pngBytes = NovaPoshtaBarcodeGenerator.RenderPng(normalizedTtn, moduleWidth, barHeight, includeText);

        Response.Headers.CacheControl = "private, max-age=86400";
        Response.Headers.ContentDisposition = $"inline; filename=\"np-ttn-{normalizedTtn}.png\"";
        Response.Headers["X-Ttn-Normalized"] = normalizedTtn;

        return File(pngBytes, "image/png");
    }

    private bool IsBarcodeAuthorized(string? providedBotSecret)
    {
        if (User?.Identity?.IsAuthenticated == true && User.IsInRole("Admin"))
        {
            return true;
        }

        var expectedSecret = configuration["Telegram:BotSecret"]
            ?? configuration["TELEGRAM_BOT_SECRET"];

        if (string.IsNullOrWhiteSpace(expectedSecret) || string.IsNullOrEmpty(providedBotSecret))
        {
            return false;
        }

        var providedBytes = Encoding.UTF8.GetBytes(providedBotSecret);
        var expectedBytes = Encoding.UTF8.GetBytes(expectedSecret);
        return CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }
}
