using System.Net;
using EcommerceBackend.Application.DTOs.Orders;
using EcommerceBackend.Application.Exceptions;
using EcommerceBackend.Application.Interfaces;
using EcommerceBackend.Application.Security;
using EcommerceBackend.Application.Services;
using EcommerceBackend.Controllers;
using EcommerceBackend.Domain.Entities;
using EcommerceBackend.Domain.Enums;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace EcommerceBackend.Tests;

public sealed class OrderPatchAndSecurityFixesTests
{
    [Fact]
    public void OrderPatchEngine_ReplaceBySku_ReturnsOldStock_DeductsNewStock_AndUsesNewCatalogPrice()
    {
        var prod15 = CreateProduct("JD-0633", "Смерека 1.5 м", price: 2419m, drop: 1930m, stock: 10);
        var prod18 = CreateProduct("JD-0634", "Смерека 1.8 м", price: 3199m, drop: 2415m, stock: 5);
        var garland = CreateProduct("JD-0263", "Гірлянда 2.8 м", price: 659m, drop: 483m, stock: 12);

        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderStatus = OrderStatus.Confirmed,
            Items =
            [
                new OrderItem
                {
                    Id = Guid.NewGuid(),
                    ProductId = prod15.Id,
                    ProductNameSnapshot = prod15.Name,
                    Quantity = 1,
                    UnitPrice = 2419m,
                    UnitDropPrice = 1930m
                },
                new OrderItem
                {
                    Id = Guid.NewGuid(),
                    ProductId = garland.Id,
                    ProductNameSnapshot = garland.Name,
                    Quantity = 2,
                    UnitPrice = 600m, // Історична ціна на момент замовлення (нижча за поточну 659)
                    UnitDropPrice = 483m
                }
            ]
        };

        var (byId, bySku) = BuildLookups(prod15, prod18, garland);
        var request = new PatchOrderRequest
        {
            ItemOperations =
            [
                new OrderItemOperationDto
                {
                    Action = "replace",
                    OldSku = "jd-0633",
                    Sku = "jd-0634"
                }
            ]
        };

        var plan = OrderPatchEngine.PlanItemChanges(order, request, byId, bySku);

        Assert.True(plan.ItemsModified);
        Assert.Equal(2, plan.Items.Count);
        // Смерека 1.5 м повертається на склад (+1), Смерека 1.8 м списується (-1), гірлянда без змін
        Assert.Equal(+1, plan.StockAdjustments[prod15.Id]);
        Assert.Equal(-1, plan.StockAdjustments[prod18.Id]);
        Assert.False(plan.StockAdjustments.ContainsKey(garland.Id));

        var replacedLine = Assert.Single(plan.Items, i => i.ProductId == prod18.Id);
        Assert.Equal(1, replacedLine.Quantity);
        Assert.Equal(3199m, replacedLine.UnitPrice);
        Assert.Equal(2415m, replacedLine.UnitDropPrice);

        // Історична ціна неторкнутої гірлянди збережена (600 грн, а не нова 659 грн)
        var untouchedLine = Assert.Single(plan.Items, i => i.ProductId == garland.Id);
        Assert.Equal(600m, untouchedLine.UnitPrice);
        Assert.Equal(2, untouchedLine.Quantity);
    }

    [Fact]
    public void OrderPatchEngine_FullItemsMode_PreservesHistoricalPrices_AndSupportsCustomUnitPrice()
    {
        var tree = CreateProduct("JD-0634", "Смерека 1.8 м", price: 3199m, drop: 2415m, stock: 8);
        var wreath = CreateProduct("JD-0240", "Вінок Люкс 50 см", price: 1399m, drop: 858m, stock: 4);

        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderStatus = OrderStatus.New,
            Items =
            [
                new OrderItem
                {
                    Id = Guid.NewGuid(),
                    ProductId = tree.Id,
                    ProductNameSnapshot = tree.Name,
                    Quantity = 1,
                    UnitPrice = 2929m, // Стара ціна у замовленні клієнта
                    UnitDropPrice = 2415m
                }
            ]
        };

        var (byId, bySku) = BuildLookups(tree, wreath);
        var request = new PatchOrderRequest
        {
            Items =
            [
                new PatchOrderItemDto { ProductId = tree.Id, Quantity = 1 },
                new PatchOrderItemDto { Sku = "JD-0240", Quantity = 1, CustomUnitPrice = 1250m }
            ]
        };

        var plan = OrderPatchEngine.PlanItemChanges(order, request, byId, bySku);

        Assert.True(plan.ItemsModified);
        var treeLine = Assert.Single(plan.Items, i => i.ProductId == tree.Id);
        Assert.Equal(2929m, treeLine.UnitPrice); // Збережено стару ціну 2929!

        var wreathLine = Assert.Single(plan.Items, i => i.ProductId == wreath.Id);
        Assert.Equal(1250m, wreathLine.UnitPrice); // Ручна ціна менеджера
        Assert.Equal(-1, plan.StockAdjustments[wreath.Id]);
    }

    [Fact]
    public void OrderPatchEngine_ThrowsInsufficientStock_WhenReplacementExceedsAvailableStock()
    {
        var oldProd = CreateProduct("JD-0633", "Смерека 1.5 м", price: 2419m, drop: 1930m, stock: 5);
        var newProd = CreateProduct("JD-0634", "Смерека 1.8 м", price: 3199m, drop: 2415m, stock: 1);

        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderStatus = OrderStatus.New,
            Items =
            [
                new OrderItem
                {
                    Id = Guid.NewGuid(),
                    ProductId = oldProd.Id,
                    ProductNameSnapshot = oldProd.Name,
                    Quantity = 2,
                    UnitPrice = 2419m,
                    UnitDropPrice = 1930m
                }
            ]
        };

        var (byId, bySku) = BuildLookups(oldProd, newProd);
        var request = new PatchOrderRequest
        {
            ItemOperations =
            [
                new OrderItemOperationDto
                {
                    Action = "replace",
                    OldSku = "JD-0633",
                    Sku = "JD-0634",
                    Quantity = 2
                }
            ]
        };

        var ex = Assert.Throws<InsufficientStockException>(() =>
            OrderPatchEngine.PlanItemChanges(order, request, byId, bySku));
        var item = Assert.Single(ex.Items);
        Assert.Equal(newProd.Id, item.ProductId);
        Assert.Equal(2, item.RequestedQuantity);
        Assert.Equal(1, item.AvailableQuantity);
    }

    [Theory]
    [InlineData(OrderStatus.Delivered)]
    [InlineData(OrderStatus.Cancelled)]
    [InlineData(OrderStatus.Refused)]
    [InlineData(OrderStatus.Returned)]
    public void OrderPatchEngine_BlocksItemModification_ForTerminalStatuses(OrderStatus terminalStatus)
    {
        var prod = CreateProduct("JD-0634", "Смерека 1.8 м", price: 3199m, drop: 2415m, stock: 5);
        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderStatus = terminalStatus,
            Items =
            [
                new OrderItem { ProductId = prod.Id, ProductNameSnapshot = prod.Name, Quantity = 1, UnitPrice = 3199m, UnitDropPrice = 2415m }
            ]
        };

        var (byId, bySku) = BuildLookups(prod);
        var request = new PatchOrderRequest
        {
            ItemOperations = [new OrderItemOperationDto { Action = "add", Sku = "JD-0634", Quantity = 1 }]
        };

        Assert.Throws<InvalidOperationException>(() =>
            OrderPatchEngine.PlanItemChanges(order, request, byId, bySku));
    }

    [Fact]
    public async Task BotOrdersController_EnforcesBotSecret_AndDelegatesPatchWithTelegramActorLabel()
    {
        var stubOrderService = new RecordingOrderService();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Telegram:BotSecret"] = "bot-secret-xyz"
            })
            .Build();

        var controller = new BotOrdersController(stubOrderService, config);

        var unauthorized = await controller.PatchByNumber(
            128,
            new PatchOrderRequest { DeliveryWarehouseName = "Відділення №5" },
            "wrong-secret",
            CancellationToken.None);
        Assert.IsType<UnauthorizedResult>(unauthorized.Result);
        Assert.False(stubOrderService.PatchCalled);

        var ok = await controller.PatchByNumber(
            128,
            new PatchOrderRequest
            {
                ItemOperations = [new OrderItemOperationDto { Action = "replace", OldSku = "JD-0633", Sku = "JD-0634" }]
            },
            "bot-secret-xyz",
            CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(ok.Result);
        var detail = Assert.IsType<AdminOrderDetailResponse>(okResult.Value);
        Assert.Equal(128, detail.OrderNumber);
        Assert.True(stubOrderService.PatchCalled);
        Assert.Equal("Telegram-бот", stubOrderService.LastActorLabel);
    }

    [Fact]
    public void OrdersController_MaskPublicOrderPii_RedactsPhoneEmailAndSurname()
    {
        var raw = new OrderResponse(
            Guid.NewGuid(),
            128,
            "pub123",
            "Христина",
            "Свирид",
            "Христина Свирид",
            "+380773372705",
            "khrystyna@example.com",
            "Код домофону 12",
            "Ворохта",
            "Відділення №1",
            OrderStatus.Confirmed,
            PaymentMethod.CashOnDelivery,
            PaymentStatus.Pending,
            3199m,
            DateTime.UtcNow,
            []);

        var masked = OrdersController.MaskPublicOrderPii(raw);

        Assert.Equal("Христина", masked.CustomerFirstName);
        Assert.Equal("С.", masked.CustomerLastName);
        Assert.Equal("Христина С.", masked.CustomerFullName);
        Assert.DoesNotContain("773372", masked.CustomerPhone);
        Assert.EndsWith("705", masked.CustomerPhone);
        Assert.Equal("k***@example.com", masked.CustomerEmail);
    }

    [Theory]
    [InlineData("http://127.0.0.1/admin", false)]
    [InlineData("http://localhost:8080/health", false)]
    [InlineData("http://169.254.169.254/latest/meta-data/", false)]
    [InlineData("http://10.0.0.15/secret.jpg", false)]
    [InlineData("http://192.168.1.1/router.png", false)]
    [InlineData("http://postgres.railway.internal:5432/a.jpg", false)]
    [InlineData("https://cdn.example.com:8443/a.jpg", false)]
    [InlineData("https://user:pass@cdn.example.com/a.jpg", false)]
    [InlineData("https://pub-579e9008393e47219443a996a9a7c1d9.r2.dev/products/tree.webp", true)]
    [InlineData("https://www.jingledecor.com.ua/images/logo.png", true)]
    public void MonobankIconService_BlocksSsrfTargets_AndAllowsPublicHttpsAssets(string url, bool expectedSafe)
    {
        var parsed = Uri.TryCreate(url, UriKind.Absolute, out var uri);
        Assert.True(parsed);
        Assert.Equal(expectedSafe, MonobankIconService.IsSafeExternalImageUri(uri));
    }

    [Fact]
    public async Task MonobankIconService_ReadBoundedStreamAsync_AbortsWhenStreamExceedsMaxBytes()
    {
        var oversized = new byte[1025];
        await using var stream = new MemoryStream(oversized);

        var result = await MonobankIconService.ReadBoundedStreamAsync(stream, maxBytes: 1024);
        Assert.Null(result);

        stream.Position = 0;
        await using var okResult = await MonobankIconService.ReadBoundedStreamAsync(stream, maxBytes: 1025);
        Assert.NotNull(okResult);
        Assert.Equal(1025, okResult!.Length);
    }

    [Fact]
    public void JwtTokenService_SupportsJwtSecretEnvFallback_AndEmbedsPasswordVersionClaim()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["JWT_SECRET"] = "SuperSecureProductionJwtSecretWithMoreThan32Chars!"
            })
            .Build();

        var service = new JwtTokenService(config);
        var admin = new Admin
        {
            Id = Guid.NewGuid(),
            Username = "daniil",
            PasswordHash = "100000.salt1.hash1",
            Role = "Admin"
        };

        var (token1, _) = service.GenerateToken(admin);
        Assert.False(string.IsNullOrWhiteSpace(token1));

        var ver1 = JwtTokenService.ComputePasswordVersion("100000.salt1.hash1");
        var ver2 = JwtTokenService.ComputePasswordVersion("100000.salt2.hash2");
        Assert.NotEqual(ver1, ver2);
    }

    [Fact]
    public void ReferralWalletLedger_PreventsPhantomBalance_AfterOrderReturnAndPayoutRejection()
    {
        // Сценарій з аудиту:
        // 1. Замовлення доставлено (+500) -> подано заявку на виведення 500 (Pending) -> доступно 0
        Assert.Equal(0m, ReferralService.CalculateAvailableWalletBalance(netPaidRewards: 500m, completedPayouts: 0m, pendingPayouts: 500m));

        // 2. Покупець повернув замовлення -> netPaidRewards стає 0.
        // Навіть після відхилення заявки адміном (pendingPayouts -> 0), баланс залишається 0, а не +500!
        Assert.Equal(0m, ReferralService.CalculateAvailableWalletBalance(netPaidRewards: 0m, completedPayouts: 0m, pendingPayouts: 0m));

        // 3. Якщо 500 вже встигли реально виплатити (completedPayouts = 500), а замовлення повернули (netPaidRewards = 0),
        // то нове замовлення на +300 покриває мінус, і доступний баланс досі 0 (поки не перекриє 500).
        Assert.Equal(0m, ReferralService.CalculateAvailableWalletBalance(netPaidRewards: 300m, completedPayouts: 500m, pendingPayouts: 0m));
        Assert.Equal(150m, ReferralService.CalculateAvailableWalletBalance(netPaidRewards: 650m, completedPayouts: 500m, pendingPayouts: 0m));
    }

    private static Product CreateProduct(string sku, string name, decimal price, decimal drop, int stock, bool active = true) =>
        new()
        {
            Id = Guid.NewGuid(),
            CategoryId = Guid.NewGuid(),
            Sku = sku,
            Slug = sku.ToLowerInvariant(),
            Name = name,
            Price = price,
            DropPrice = drop,
            Stock = stock,
            IsActive = active
        };

    private static (Dictionary<Guid, Product> ById, Dictionary<string, Product> BySku) BuildLookups(params Product[] products) =>
        (
            products.ToDictionary(p => p.Id),
            products.ToDictionary(p => p.Sku.ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)
        );

    private sealed class RecordingOrderService : IOrderService
    {
        public bool PatchCalled { get; private set; }
        public string? LastActorLabel { get; private set; }

        public Task<AdminOrderDetailResponse> PatchOrderByNumberAsync(
            int orderNumber,
            PatchOrderRequest request,
            Guid? adminId = null,
            string? actorLabel = null,
            CancellationToken cancellationToken = default)
        {
            PatchCalled = true;
            LastActorLabel = actorLabel;
            return Task.FromResult(new AdminOrderDetailResponse(
                Guid.NewGuid(),
                orderNumber,
                "pub",
                "Іван",
                "Петренко",
                "Іван Петренко",
                "+380671112233",
                null,
                null,
                null,
                "Київ",
                null,
                "Відділення №1",
                OrderStatus.Confirmed,
                PaymentMethod.CashOnDelivery,
                PaymentStatus.Pending,
                3199m,
                784m,
                null,
                DateTime.UtcNow,
                DateTime.UtcNow,
                [],
                []));
        }

        public Task<OrderResponse> CreateAsync(CreateOrderRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<OrderResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<AdminOrderDetailResponse?> GetAdminOrderDetailAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<AdminOrderDetailResponse?> GetAdminOrderDetailByNumberAsync(int orderNumber, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<OrderResponse?> GetByPublicIdAsync(string publicId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<OrderResponse> CancelByPublicIdAsync(string publicId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<PagedOrderListResponse> GetAllAsync(OrderListQuery query, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<OrderResponse> UpdateStatusAsync(Guid id, UpdateOrderStatusRequest request, Guid? adminId = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<OrderResponse> UpdateStatusByNumberAsync(int orderNumber, UpdateOrderStatusRequest request, Guid? adminId = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<AdminOrderDetailResponse?> UpdateCommentAsync(Guid id, string? comment, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<OrderPaymentConfirmationResponse> ConfirmPaymentAsync(Guid id, ConfirmOrderPaymentRequest? request = null, Guid? adminId = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<OrderPaymentConfirmationResponse> ProcessPaymentWebhookAsync(PaymentWebhookRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<AdminOrderDetailResponse> PatchOrderAsync(Guid id, PatchOrderRequest request, Guid? adminId = null, string? actorLabel = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    [Fact]
    public async Task PaymentsWebhook_PropagatesTransientInvalidOperationException_ButReturns200OnDomainConflict()
    {
        var monobankTransient = new StubWebhookMonobankService
        {
            ExceptionToThrow = new InvalidOperationException("Timeout expired obtaining connection from pool")
        };
        var controller1 = CreateWebhookController(monobankTransient);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller1.HandleMonobankWebhook(CancellationToken.None));

        var monobankDomain = new StubWebhookMonobankService
        {
            ExceptionToThrow = new DomainConflictException("Не можна підтвердити оплату для скасованого або поверненого замовлення.")
        };
        var controller2 = CreateWebhookController(monobankDomain);
        var res = await controller2.HandleMonobankWebhook(CancellationToken.None);
        Assert.IsType<OkResult>(res);
    }

    [Fact]
    public async Task BotProductSearch_FiltersBySkuAndReturnsMarginAndStock()
    {
        var stubProductService = new StubBotProductService();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Telegram:BotSecret"] = "secret-123" })
            .Build();
        var controller = new BotOrdersController(new RecordingOrderService(), config);

        var result = await controller.SearchProducts(stubProductService, "0634", "secret-123");
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var items = Assert.IsAssignableFrom<IReadOnlyList<BotProductSearchItemDto>>(ok.Value);
        var single = Assert.Single(items);
        Assert.Equal("JD-0634", single.Sku);
        Assert.Equal(784m, single.Margin);
        Assert.Equal(12, single.Stock);
        Assert.True(stubProductService.LastQuery?.Summary);
        Assert.Equal(true, stubProductService.LastQuery?.OnlyActive);
    }

    private static PaymentsController CreateWebhookController(IMonobankService monobankService)
    {
        var controller = new PaymentsController(
            new RecordingOrderService(),
            monobankService,
            new ConfigurationBuilder().Build(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PaymentsController>.Instance);

        var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        var json = "{\"invoiceId\":\"inv-99\",\"status\":\"success\",\"amount\":10000,\"ccy\":980,\"reference\":\"ref-99\"}";
        httpContext.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        httpContext.Request.Headers["X-Sign"] = "valid";
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        return controller;
    }

    private sealed class StubBotProductService : IProductService
    {
        public EcommerceBackend.Application.DTOs.Products.ProductQueryParameters? LastQuery { get; private set; }

        public Task<EcommerceBackend.Application.DTOs.Products.PagedResult<EcommerceBackend.Application.DTOs.Products.ProductDto>> GetAllAsync(
            EcommerceBackend.Application.DTOs.Products.ProductQueryParameters query,
            CancellationToken cancellationToken = default)
        {
            LastQuery = query;
            return Task.FromResult(new EcommerceBackend.Application.DTOs.Products.PagedResult<EcommerceBackend.Application.DTOs.Products.ProductDto>
            {
                Items =
                [
                    new EcommerceBackend.Application.DTOs.Products.ProductDto
                    {
                        Id = Guid.NewGuid(),
                        Sku = "JD-0634",
                        Name = "Штучна лита ялинка Смерека 1.8 м",
                        Price = 3199m,
                        DropPrice = 2415m,
                        Stock = 12,
                        IsActive = true
                    }
                ],
                TotalCount = 1,
                PageNumber = 1,
                PageSize = 15,
                TotalPages = 1
            });
        }

        public Task<EcommerceBackend.Application.DTOs.Products.PagedResult<EcommerceBackend.Application.DTOs.Products.PublicProductDto>> GetPublicAllAsync(EcommerceBackend.Application.DTOs.Products.ProductQueryParameters query, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EcommerceBackend.Application.DTOs.Products.ProductDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EcommerceBackend.Application.DTOs.Products.PublicProductDto?> GetPublicByIdAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EcommerceBackend.Application.DTOs.Products.ProductDto?> GetBySlugAsync(string slug, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EcommerceBackend.Application.DTOs.Products.PublicProductDto?> GetPublicBySlugAsync(string slug, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EcommerceBackend.Application.DTOs.Products.ProductDto> CreateAsync(EcommerceBackend.Application.DTOs.Products.CreateProductDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EcommerceBackend.Application.DTOs.Products.ProductDto?> UpdateAsync(Guid id, EcommerceBackend.Application.DTOs.Products.UpdateProductDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<EcommerceBackend.Application.DTOs.Products.ProductDto> UploadImageToProductAsync(Guid productId, Microsoft.AspNetCore.Http.IFormFile file, bool isMainImage, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<EcommerceBackend.Application.DTOs.Products.ProductDto?> UpdateStatusAsync(Guid id, bool isActive, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> SoftDeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> UpdateStockAsync(Guid id, int stock, CancellationToken cancellationToken = default)
        {
            LastUpdatedStock = stock;
            return Task.FromResult(true);
        }
        public Task<bool> ExistsBySkuOrSlugAsync(string sku, string slug, Guid? excludeId = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public int? LastUpdatedStock { get; private set; }

        public Task<EcommerceBackend.Application.DTOs.Products.ProductDto?> GetBySkuAsync(string sku, CancellationToken cancellationToken = default)
        {
            if (!string.Equals(sku, "JD-0634", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult<EcommerceBackend.Application.DTOs.Products.ProductDto?>(null);

            return Task.FromResult<EcommerceBackend.Application.DTOs.Products.ProductDto?>(new EcommerceBackend.Application.DTOs.Products.ProductDto
            {
                Id = Guid.NewGuid(),
                Sku = "JD-0634",
                Name = "Штучна лита ялинка Смерека 1.8 м",
                Price = 3199m,
                DropPrice = 2415m,
                Stock = 12,
                IsActive = true
            });
        }
    }

    [Fact]
    public async Task BotManagementController_RejectsWrongSecret_AndUpdatesStockBySku()
    {
        var stubProductService = new StubBotProductService();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Telegram:BotSecret"] = "secret-123" })
            .Build();
        var controller = new BotManagementController(
            stubProductService,
            null!,
            null!,
            null!,
            config);

        var unauthorized = await controller.UpdateStockBySku(
            "JD-0634",
            new EcommerceBackend.Application.DTOs.Products.UpdateStockDto { Stock = 0 },
            "wrong-secret",
            CancellationToken.None);
        Assert.IsType<UnauthorizedResult>(unauthorized.Result);

        var okResult = await controller.UpdateStockBySku(
            "jd-0634",
            new EcommerceBackend.Application.DTOs.Products.UpdateStockDto { Stock = 0 },
            "secret-123",
            CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(okResult.Result);
        var dto = Assert.IsType<BotProductSearchItemDto>(ok.Value);
        Assert.Equal("JD-0634", dto.Sku);
        Assert.Equal(0, dto.Stock);
        Assert.Equal(0, stubProductService.LastUpdatedStock);
    }

    private sealed class StubWebhookMonobankService : IMonobankService
    {
        public Exception? ExceptionToThrow { get; init; }
        public Task<bool> VerifyWebhookSignatureAsync(byte[] rawBodyBytes, string? xSignBase64, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<OrderPaymentConfirmationResponse?> ProcessWebhookAsync(MonobankWebhookPayload payload, CancellationToken cancellationToken = default) =>
            ExceptionToThrow is not null ? Task.FromException<OrderPaymentConfirmationResponse?>(ExceptionToThrow) : Task.FromResult<OrderPaymentConfirmationResponse?>(null);
        public Task<MonobankInvoiceResponse> CreateInvoiceForOrderAsync(string orderPublicId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<MonobankInvoiceResponse> CreateFiscalInvoiceAsync(CreateFiscalInvoiceRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<MonobankInvoiceResponse> CreateCustomInvoiceAsync(CreateCustomMonobankInvoiceRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<MonobankOrderPaymentStatusResponse?> GetOrderPaymentStatusAsync(string orderPublicId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<MonobankInvoiceStatusResponse> GetInvoiceStatusAsync(string invoiceId, bool requireOrderMatch = true, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<MonobankFiscalChecksResponse> GetFiscalChecksAsync(string invoiceId, bool requireOrderMatch = true, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<byte[]?> GetFiscalCheckPdfBytesAsync(string invoiceId, bool requireOrderMatch = true, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
