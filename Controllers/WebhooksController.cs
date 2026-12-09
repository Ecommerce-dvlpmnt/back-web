using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using EcommerceBackend.Application.DTOs.Finance;
using EcommerceBackend.Application.Interfaces;
using EcommerceBackend.Application.Services;
using EcommerceBackend.Middleware;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EcommerceBackend.Controllers;

[ApiController]
[Route("api/webhooks")]
[Produces("application/json")]
public sealed class WebhooksController(
    IFinanceService financeService,
    IConfiguration configuration,
    ILogger<WebhooksController> logger) : ControllerBase
{
    /// <summary>
    /// Захищений вебхук авто-імпорту рекламних витрат (наприклад, Google Ads Script) без поллінгу.
    /// </summary>
    [HttpPost("ad-spend")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AdSpendWebhookResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AdSpendWebhookResponse>> ImportAdSpend(
        [FromBody] AdSpendWebhookRequest? request,
        [FromHeader(Name = "X-AdSpend-Secret")] string? providedSecret,
        CancellationToken cancellationToken)
    {
        var expectedSecret = configuration["AdSpendWebhook:Secret"];
        if (string.IsNullOrWhiteSpace(expectedSecret) || !SecretsMatch(providedSecret, expectedSecret))
        {
            logger.LogWarning("Відхилено вебхук ad-spend: недійсний або відсутній заголовок X-AdSpend-Secret.");
            return Unauthorized();
        }

        var validationError = FinanceService.ValidateAdSpendWebhookRequest(request);
        if (validationError is not null)
        {
            var traceId = Activity.Current?.TraceId.ToString() ?? HttpContext?.TraceIdentifier ?? string.Empty;
            return BadRequest(new ErrorResponse(StatusCodes.Status400BadRequest, validationError, traceId));
        }

        var response = await financeService.UpsertAdSpendWebhookAsync(request!, cancellationToken);
        return Ok(response);
    }

    private static bool SecretsMatch(string? provided, string expected)
    {
        if (string.IsNullOrEmpty(provided))
        {
            return false;
        }

        var providedBytes = Encoding.UTF8.GetBytes(provided);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        return CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }
}
