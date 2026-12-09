using System.Net;
using EcommerceBackend.Application.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace EcommerceBackend.Tests;

public sealed class FixedUsdRateTests
{
    [Fact]
    public async Task GetUsdRateAsync_ReturnsFixed46ByDefault_WithoutCallingNbu()
    {
        var handler = new ThrowingHandler();
        var service = new NbuCurrencyRateService(
            new HttpClient(handler),
            NullLogger<NbuCurrencyRateService>.Instance,
            new ConfigurationBuilder().Build());

        var rate = await service.GetUsdRateAsync(new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc));
        var info = await service.GetCurrentRatesAsync();

        Assert.Equal(46.00m, rate);
        Assert.Equal(46.00m, info.Rate);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task GetUsdRateAsync_UsesConfiguredFixedRate()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Finance:FixedUsdRate"] = "47.5" })
            .Build();
        var service = new NbuCurrencyRateService(
            new HttpClient(new ThrowingHandler()),
            NullLogger<NbuCurrencyRateService>.Instance,
            config);

        Assert.Equal(47.5m, await service.GetUsdRateAsync());
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }
}
