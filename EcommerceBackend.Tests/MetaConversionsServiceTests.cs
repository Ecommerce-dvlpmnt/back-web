using System.Net;
using System.Text.Json;
using EcommerceBackend.Application.Options;
using EcommerceBackend.Application.Services;
using EcommerceBackend.Data;
using EcommerceBackend.Domain.Entities;
using EcommerceBackend.Domain.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace EcommerceBackend.Tests;

public sealed class MetaConversionsServiceTests
{
    [Theory]
    [InlineData("+38 (050) 123-45-67", "380501234567")]
    [InlineData("050-123-45-67", "380501234567")]
    [InlineData("0501234567", "380501234567")]
    [InlineData("380501234567", "380501234567")]
    [InlineData("501234567", "380501234567")]
    public void NormalizePhoneForMeta_FormatsUkrainianPhoneAs380Digits(string raw, string expected)
    {
        var actual = MetaConversionsService.NormalizePhoneForMeta(raw);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("  Київ  ", "київ")]
    [InlineData("Івано-Франківськ", "іванофранківськ")]
    [InlineData("Кам'янець-Подільський", "камянецьподільський")]
    [InlineData("Камʼянець-Подільський", "камянецьподільський")]
    [InlineData("м. Дніпро, обл.", "мдніпрообл")]
    public void NormalizeCityForMeta_RemovesSpacesAndPunctuationInLowercase(string raw, string expected)
    {
        var actual = MetaConversionsService.NormalizeCityForMeta(raw);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BuildPurchasePayload_SerializesExactMetaSpec_AndOmitsNullFields()
    {
        var orderId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var product1Id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var product2Id = Guid.Parse("ffffffff-0000-1111-2222-333333333333");

        var order = new Order
        {
            Id = orderId,
            OrderNumber = 105,
            PublicId = "abc123public",
            CustomerFirstName = " Олена ",
            CustomerLastName = " Коваленко ",
            CustomerPhone = "+38 (067) 987-65-43",
            CustomerEmail = null, // must be omitted in JSON
            DeliveryCityName = "Івано-Франківськ",
            PaymentMethod = PaymentMethod.CashOnDelivery,
            TotalPrice = 1497.00m,
            Fbp = "fb.1.1700000000123.987654321",
            Fbc = null, // must be omitted in JSON
            ClientIpAddress = "203.0.113.42",
            ClientUserAgent = "Mozilla/5.0 TestBrowser",
            EventSourceUrl = null, // should fallback to https://jingledecor.com.ua
            Items =
            [
                new OrderItem
                {
                    Id = Guid.NewGuid(),
                    OrderId = orderId,
                    ProductId = product1Id,
                    ProductNameSnapshot = "Ялинка Ковалівська 1.8 м",
                    Quantity = 1,
                    UnitPrice = 1098.00m,
                    Product = new Product { Id = product1Id, Sku = "JD-0101", Name = "Ялинка Ковалівська 1.8 м", Slug = "yalynka" }
                },
                new OrderItem
                {
                    Id = Guid.NewGuid(),
                    OrderId = orderId,
                    ProductId = product2Id,
                    ProductNameSnapshot = "Набір куль 12 шт",
                    Quantity = 2,
                    UnitPrice = 199.50m
                }
            ]
        };

        var options = new MetaCapiOptions
        {
            Enabled = true,
            PixelId = "999888777",
            AccessToken = "secret-token",
            TestEventCode = "TEST12345"
        };

        var payload = MetaConversionsService.BuildPurchasePayload(order, options, eventTimeOverride: 1733260000L);
        var json = MetaConversionsService.SerializePayload(payload);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("TEST12345", root.GetProperty("test_event_code").GetString());

        var evt = Assert.Single(root.GetProperty("data").EnumerateArray());
        Assert.Equal("Purchase", evt.GetProperty("event_name").GetString());
        Assert.Equal(1733260000L, evt.GetProperty("event_time").GetInt64());
        Assert.Equal($"purchase_{orderId}", evt.GetProperty("event_id").GetString());
        Assert.Equal("website", evt.GetProperty("action_source").GetString());
        Assert.Equal("https://jingledecor.com.ua", evt.GetProperty("event_source_url").GetString());

        var userData = evt.GetProperty("user_data");
        Assert.Equal(
            MetaConversionsService.ComputeSha256Hex("380679876543"),
            Assert.Single(userData.GetProperty("ph").EnumerateArray()).GetString());
        Assert.False(userData.TryGetProperty("em", out _));
        Assert.False(userData.TryGetProperty("fbc", out _));
        Assert.Equal(
            MetaConversionsService.ComputeSha256Hex("олена"),
            Assert.Single(userData.GetProperty("fn").EnumerateArray()).GetString());
        Assert.Equal(
            MetaConversionsService.ComputeSha256Hex("коваленко"),
            Assert.Single(userData.GetProperty("ln").EnumerateArray()).GetString());
        Assert.Equal(
            MetaConversionsService.ComputeSha256Hex("іванофранківськ"),
            Assert.Single(userData.GetProperty("ct").EnumerateArray()).GetString());
        Assert.Equal(
            MetaConversionsService.ComputeSha256Hex("ua"),
            Assert.Single(userData.GetProperty("country").EnumerateArray()).GetString());
        Assert.Equal("203.0.113.42", userData.GetProperty("client_ip_address").GetString());
        Assert.Equal("Mozilla/5.0 TestBrowser", userData.GetProperty("client_user_agent").GetString());
        Assert.Equal("fb.1.1700000000123.987654321", userData.GetProperty("fbp").GetString());

        var customData = evt.GetProperty("custom_data");
        Assert.Equal("UAH", customData.GetProperty("currency").GetString());
        Assert.Equal(1497.00m, customData.GetProperty("value").GetDecimal());
        Assert.Equal("105", customData.GetProperty("order_id").GetString());
        Assert.Equal("product", customData.GetProperty("content_type").GetString());
        Assert.Equal(3, customData.GetProperty("num_items").GetInt32());

        var contents = customData.GetProperty("contents").EnumerateArray().ToArray();
        Assert.Equal(2, contents.Length);
        Assert.Equal("JD-0101", contents[0].GetProperty("id").GetString());
        Assert.Equal(1, contents[0].GetProperty("quantity").GetInt32());
        Assert.Equal(1098.00m, contents[0].GetProperty("item_price").GetDecimal());

        Assert.Equal(product2Id.ToString(), contents[1].GetProperty("id").GetString());
        Assert.Equal(2, contents[1].GetProperty("quantity").GetInt32());
        Assert.Equal(199.50m, contents[1].GetProperty("item_price").GetDecimal());
    }

    [Fact]
    public void BuildPurchasePayload_OmitsTestEventCode_WhenNullOrEmpty()
    {
        var order = CreateSampleOrder();
        var options = new MetaCapiOptions
        {
            Enabled = true,
            PixelId = "123",
            AccessToken = "tok",
            TestEventCode = "   "
        };

        var json = MetaConversionsService.SerializePayload(MetaConversionsService.BuildPurchasePayload(order, options));
        using var doc = JsonDocument.Parse(json);
        Assert.False(doc.RootElement.TryGetProperty("test_event_code", out _));
    }

    [Fact]
    public void ClientRequestMetadataExtractor_ExtractsFirstValidForwardedIp_AndUserAgent()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Forwarded-For"] = "unknown, 198.51.100.25:54321, 172.68.1.10";
        context.Request.Headers.UserAgent = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0)";
        context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.2");

        var (ip, ua) = ClientRequestMetadataExtractor.Extract(context);

        Assert.Equal("198.51.100.25", ip);
        Assert.Equal("Mozilla/5.0 (iPhone; CPU iPhone OS 17_0)", ua);
    }

    [Fact]
    public void ClientRequestMetadataExtractor_FallsBackToNormalizedRemoteIp_WhenHeaderMissing()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:203.0.113.99");

        var (ip, ua) = ClientRequestMetadataExtractor.Extract(context);

        Assert.Equal("203.0.113.99", ip);
        Assert.Null(ua);
    }

    [Fact]
    public async Task SendPurchaseForLoadedOrderAsync_SendsOnce_MarksSent_AndSkipsSecondAttempt()
    {
        var callCount = 0;
        Uri? capturedUri = null;

        using var handler = new DelegateHttpMessageHandler((req, _) =>
        {
            callCount++;
            capturedUri = req.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"events_received\":1}")
            });
        });

        await using var dbContext = CreateDummyDbContext();
        var service = new MetaConversionsService(
            new HttpClient(handler),
            dbContext,
            Options.Create(new MetaCapiOptions
            {
                Enabled = true,
                PixelId = "1234567890",
                AccessToken = "EAABsbCS1iHgBO",
                ApiVersion = "v21.0"
            }),
            NullLogger<MetaConversionsService>.Instance);

        var order = CreateSampleOrder();
        var savedCount = 0;

        var firstResult = await service.SendPurchaseForLoadedOrderAsync(order, _ =>
        {
            savedCount++;
            return Task.CompletedTask;
        });

        var secondResult = await service.SendPurchaseForLoadedOrderAsync(order, _ =>
        {
            savedCount++;
            return Task.CompletedTask;
        });

        Assert.True(firstResult);
        Assert.False(secondResult);
        Assert.True(order.MetaPurchaseSent);
        Assert.Equal(1, callCount);
        Assert.Equal(1, savedCount);
        Assert.Equal("https://graph.facebook.com/v21.0/1234567890/events?access_token=EAABsbCS1iHgBO", capturedUri?.ToString());
    }

    [Fact]
    public async Task SendPurchaseForLoadedOrderAsync_NeverThrows_OnHttpErrorOrTimeout()
    {
        using var errorHandler = new DelegateHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("{\"error\":{\"message\":\"Invalid OAuth access token.\"}}")
            }));

        await using var dbContext = CreateDummyDbContext();
        var errorService = new MetaConversionsService(
            new HttpClient(errorHandler),
            dbContext,
            Options.Create(new MetaCapiOptions
            {
                Enabled = true,
                PixelId = "1234567890",
                AccessToken = "bad-token"
            }),
            NullLogger<MetaConversionsService>.Instance);

        var order1 = CreateSampleOrder();
        var errorResult = await errorService.SendPurchaseForLoadedOrderAsync(order1);
        Assert.False(errorResult);
        Assert.False(order1.MetaPurchaseSent);

        using var slowHandler = new DelegateHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var timeoutService = new MetaConversionsService(
            new HttpClient(slowHandler),
            dbContext,
            Options.Create(new MetaCapiOptions
            {
                Enabled = true,
                PixelId = "1234567890",
                AccessToken = "valid-token"
            }),
            NullLogger<MetaConversionsService>.Instance);

        var order2 = CreateSampleOrder();
        var timeoutResult = await timeoutService.SendPurchaseForLoadedOrderAsync(
            order2,
            timeoutOverride: TimeSpan.FromMilliseconds(80));

        Assert.False(timeoutResult);
        Assert.False(order2.MetaPurchaseSent);
    }

    private static Order CreateSampleOrder()
    {
        var orderId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        return new Order
        {
            Id = orderId,
            OrderNumber = 77,
            PublicId = "samplepublicid77",
            CustomerFirstName = "Іван",
            CustomerLastName = "Петренко",
            CustomerPhone = "+380501112233",
            CustomerEmail = "Ivan@Example.com",
            DeliveryCityName = "Київ",
            PaymentMethod = PaymentMethod.CashOnDelivery,
            TotalPrice = 899.00m,
            EventSourceUrl = "https://www.jingledecor.com.ua/checkout",
            Items =
            [
                new OrderItem
                {
                    Id = Guid.NewGuid(),
                    OrderId = orderId,
                    ProductId = productId,
                    ProductNameSnapshot = "Гірлянда Роса 100 м",
                    Quantity = 1,
                    UnitPrice = 899.00m,
                    Product = new Product { Id = productId, Sku = "JD-0200", Name = "Гірлянда Роса 100 м", Slug = "girlyanda" }
                }
            ]
        };
    }

    private static AppDbContext CreateDummyDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=test;Username=test;Password=test")
            .Options;

        return new AppDbContext(options);
    }

    private sealed class DelegateHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }
}
