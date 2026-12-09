using System.Reflection;
using System.Text.Json;
using EcommerceBackend.Application.DTOs.Finance;
using EcommerceBackend.Application.Interfaces;
using EcommerceBackend.Application.Services;
using EcommerceBackend.Controllers;
using EcommerceBackend.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace EcommerceBackend.Tests;

public sealed class AdSpendWebhookTests
{
    [Fact]
    public void ImportAdSpend_HasAllowAnonymousAttribute()
    {
        var method = typeof(WebhooksController).GetMethod(nameof(WebhooksController.ImportAdSpend));
        Assert.NotNull(method);
        Assert.NotNull(method.GetCustomAttribute<AllowAnonymousAttribute>());
    }

    [Theory]
    [InlineData(null, "valid-secret")]
    [InlineData("", "valid-secret")]
    [InlineData("   ", "valid-secret")]
    [InlineData("configured-secret", null)]
    [InlineData("configured-secret", "")]
    [InlineData("configured-secret", "wrong-secret")]
    public async Task ImportAdSpend_ReturnsUnauthorized_WhenSecretIsEmptyOrMismatched(
        string? configuredSecret,
        string? headerSecret)
    {
        var fakeFinance = new FakeFinanceService();
        var controller = CreateController(fakeFinance, configuredSecret);

        var result = await controller.ImportAdSpend(CreateValidRequest(), headerSecret, CancellationToken.None);

        Assert.IsType<UnauthorizedResult>(result.Result);
        Assert.False(fakeFinance.WebhookCalled);
    }

    [Theory]
    [InlineData("", "UAH", "2026-12-09", 100)]
    [InlineData("   ", "UAH", "2026-12-09", 100)]
    [InlineData("Google Ads", "EUR", "2026-12-09", 100)]
    [InlineData("Google Ads", "", "2026-12-09", 100)]
    [InlineData("Google Ads", "UAH", "09.12.2026", 100)]
    [InlineData("Google Ads", "UAH", "2026-13-40", 100)]
    [InlineData("Google Ads", "UAH", "2026-12-09", -0.01)]
    public async Task ImportAdSpend_ReturnsBadRequest_WhenPayloadIsInvalid(
        string source,
        string currency,
        string date,
        decimal amount)
    {
        var fakeFinance = new FakeFinanceService();
        var controller = CreateController(fakeFinance, "super-secret-123");
        var badRequest = new AdSpendWebhookRequest
        {
            Source = source,
            Currency = currency,
            Items = [new AdSpendWebhookItemDto { Date = date, Amount = amount }]
        };

        var result = await controller.ImportAdSpend(badRequest, "super-secret-123", CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.False(fakeFinance.WebhookCalled);
    }

    [Fact]
    public async Task ImportAdSpend_ReturnsBadRequest_WhenItemsListIsEmpty()
    {
        var fakeFinance = new FakeFinanceService();
        var controller = CreateController(fakeFinance, "super-secret-123");
        var request = new AdSpendWebhookRequest
        {
            Source = "Google Ads",
            Currency = "UAH",
            Items = []
        };

        var result = await controller.ImportAdSpend(request, "super-secret-123", CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.False(fakeFinance.WebhookCalled);
    }

    [Fact]
    public async Task ImportAdSpend_ReturnsOkJson_WhenSecretAndPayloadAreValid()
    {
        var fakeFinance = new FakeFinanceService();
        var controller = CreateController(fakeFinance, "super-secret-123");

        var result = await controller.ImportAdSpend(CreateValidRequest(), "super-secret-123", CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var payload = Assert.IsType<AdSpendWebhookResponse>(okResult.Value);
        Assert.True(payload.Ok);
        Assert.Equal(2, payload.Processed);
        Assert.True(fakeFinance.WebhookCalled);

        var json = JsonSerializer.Serialize(payload);
        Assert.Equal("{\"ok\":true,\"processed\":2}", json);
    }

    [Fact]
    public async Task ReconcileAdSpendWebhookItems_CreatesNoonUtcAutoRecords_AndSkipsZeroNewItems()
    {
        var rateService = new StubCurrencyRateService(42.00m);
        var existing = new List<AdSpend>();
        var request = new AdSpendWebhookRequest
        {
            Source = " Google Ads ",
            Currency = "UAH",
            Items =
            [
                new AdSpendWebhookItemDto { Date = "2026-12-09", Amount = 1470.00m, Note = null },
                new AdSpendWebhookItemDto { Date = "2026-12-08", Amount = 0m, Note = "Auto: Google Ads" }
            ]
        };

        var (toAdd, toRemove, processed) = await FinanceService.ReconcileAdSpendWebhookItemsAsync(
            request,
            existing,
            rateService);

        Assert.Equal(2, processed);
        Assert.Empty(toRemove);
        var created = Assert.Single(toAdd);
        Assert.Equal("Google Ads", created.Source);
        Assert.Null(created.RecordedByAdminId);
        Assert.Equal(new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc), created.Date);
        Assert.Equal(1470.00m, created.Amount);
        Assert.Equal(35.00m, created.AmountUsd);
        Assert.Equal(42.00m, created.ExchangeRate);
        Assert.Equal("Auto: Google Ads", created.Note);
    }

    [Fact]
    public async Task ReconcileAdSpendWebhookItems_UpdatesExistingAutoInKyivDay_NeverTouchesManual_AndRemovesAutoWhenZero()
    {
        var rateService = new StubCurrencyRateService(40.00m);
        var adminId = Guid.NewGuid();

        // 2026-12-08T22:30:00Z == 2026-12-09 00:30 in Europe/Kyiv (UTC+2)
        var existingAutoDec9 = new AdSpend
        {
            Id = Guid.NewGuid(),
            Source = "Google Ads",
            Amount = 500m,
            AmountUsd = 12.5m,
            ExchangeRate = 40m,
            Date = new DateTime(2026, 12, 8, 22, 30, 0, DateTimeKind.Utc),
            Note = "Old auto",
            RecordedByAdminId = null
        };

        // Manual entry on 2026-12-08 MUST NOT be touched
        var manualDec8 = new AdSpend
        {
            Id = Guid.NewGuid(),
            Source = "Google Ads",
            Amount = 999m,
            AmountUsd = 25m,
            ExchangeRate = 39.96m,
            Date = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc),
            Note = "Manual correction",
            RecordedByAdminId = adminId
        };

        // Existing auto entry on 2026-12-07 to be removed when amount == 0
        var existingAutoDec7 = new AdSpend
        {
            Id = Guid.NewGuid(),
            Source = "Google Ads",
            Amount = 300m,
            AmountUsd = 7.5m,
            ExchangeRate = 40m,
            Date = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc),
            Note = "Auto: Google Ads",
            RecordedByAdminId = null
        };

        var existing = new List<AdSpend> { existingAutoDec9, manualDec8, existingAutoDec7 };
        var request = new AdSpendWebhookRequest
        {
            Source = "Google Ads",
            Currency = "USD",
            Items =
            [
                new AdSpendWebhookItemDto { Date = "2026-12-09", Amount = 25.50m, Note = "Updated Google Ads" },
                new AdSpendWebhookItemDto { Date = "2026-12-08", Amount = 10.00m, Note = "Auto: Google Ads" },
                new AdSpendWebhookItemDto { Date = "2026-12-07", Amount = 0m, Note = "Auto: Google Ads" }
            ]
        };

        var (toAdd, toRemove, processed) = await FinanceService.ReconcileAdSpendWebhookItemsAsync(
            request,
            existing,
            rateService);

        Assert.Equal(3, processed);

        // 1. Existing auto record on Dec 9 (stored at 22:30Z Dec 8 = 00:30 Kyiv Dec 9) was updated in place
        Assert.Equal(25.50m, existingAutoDec9.AmountUsd);
        Assert.Equal(1020.00m, existingAutoDec9.Amount);
        Assert.Equal(40.00m, existingAutoDec9.ExchangeRate);
        Assert.Equal("Updated Google Ads", existingAutoDec9.Note);

        // 2. Manual record on Dec 8 remained completely untouched, and a new auto record was created for Dec 8
        Assert.Equal(999m, manualDec8.Amount);
        Assert.Equal("Manual correction", manualDec8.Note);
        Assert.Equal(adminId, manualDec8.RecordedByAdminId);

        var addedDec8 = Assert.Single(toAdd);
        Assert.Null(addedDec8.RecordedByAdminId);
        Assert.Equal(new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc), addedDec8.Date);
        Assert.Equal(10.00m, addedDec8.AmountUsd);
        Assert.Equal(400.00m, addedDec8.Amount);

        // 3. Existing auto record on Dec 7 with new amount 0 was removed
        var removed = Assert.Single(toRemove);
        Assert.Equal(existingAutoDec7.Id, removed.Id);
    }

    private static WebhooksController CreateController(FakeFinanceService financeService, string? secret)
    {
        var settings = new Dictionary<string, string?>();
        if (secret is not null)
        {
            settings["AdSpendWebhook:Secret"] = secret;
        }

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        return new WebhooksController(
            financeService,
            config,
            NullLogger<WebhooksController>.Instance);
    }

    private static AdSpendWebhookRequest CreateValidRequest() =>
        new()
        {
            Source = "Google Ads",
            Currency = "UAH",
            Items =
            [
                new AdSpendWebhookItemDto { Date = "2026-12-09", Amount = 1450.75m, Note = "Auto: Google Ads" },
                new AdSpendWebhookItemDto { Date = "2026-12-08", Amount = 2100.00m, Note = "Auto: Google Ads" }
            ]
        };

    private sealed class StubCurrencyRateService(decimal rate) : ICurrencyRateService
    {
        public Task<decimal> GetUsdRateAsync(DateTime? date = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(rate);

        public Task<CurrencyRateInfo> GetCurrentRatesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new CurrencyRateInfo("USD", rate, DateTime.UtcNow, "Stub"));
    }

    private sealed class FakeFinanceService : IFinanceService
    {
        public bool WebhookCalled { get; private set; }

        public Task<AdSpendWebhookResponse> UpsertAdSpendWebhookAsync(
            AdSpendWebhookRequest request,
            CancellationToken cancellationToken = default)
        {
            WebhookCalled = true;
            return Task.FromResult(new AdSpendWebhookResponse(true, request.Items?.Count ?? 0));
        }

        public Task<PartnersSummaryResponse> GetPartnersSummaryAsync(CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<AdSpendResponse> AddAdSpendAsync(CreateAdSpendRequest request, Guid? adminId = null, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<AdSpendResponse>> GetAdSpendsAsync(CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<bool> DeleteAdSpendAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<PartnerDepositResponse> AddDepositAsync(CreateDepositRequest request, Guid? currentAdminId = null, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<PartnerDepositResponse>> GetDepositsAsync(CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<bool> UpdatePartnerSettingsAsync(Guid adminId, UpdatePartnerSettingsRequest request, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();
    }
}
