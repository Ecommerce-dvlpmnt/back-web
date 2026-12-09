using System.Net;
using System.Text;
using System.Text.Json;
using EcommerceBackend.Application.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace EcommerceBackend.Tests;

public sealed class NovaPoshtaClientTests
{
    [Fact]
    public async Task GetWarehousesAsync_CachesFullCity_AndFiltersInMemoryOnSubsequentSearch()
    {
        var apiCallCount = 0;
        var cityRef = $"kyiv-test-{Guid.NewGuid():N}";

        var handler = new DelegateHandler((_, _) =>
        {
            Interlocked.Increment(ref apiCallCount);
            var json = """
                {
                  "success": true,
                  "data": [
                    { "Ref": "w1", "Description": "Відділення №1: вул. Пирогівський шлях, 135", "Number": "1", "ShortAddress": "Київ, Пирогівський шлях, 135" },
                    { "Ref": "w2", "Description": "Відділення №25: вул. Хрещатик, 22", "Number": "25", "ShortAddress": "Київ, Хрещатик, 22" },
                    { "Ref": "w3", "Description": "Поштомат №5025: вул. Хрещатик, 10", "Number": "5025", "ShortAddress": "Київ, Хрещатик, 10" }
                  ],
                  "errors": []
                }
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var client = CreateClient(handler, memoryCache);

        var full = await client.GetWarehousesAsync(cityRef);
        Assert.True(full.Success);
        Assert.Equal(3, full.Data.Count);
        Assert.Equal(1, apiCallCount);

        // Повторный вызов с search и limit обслуживается из памяти без обращения к API Новой Почты
        var filtered = await client.GetWarehousesAsync(cityRef, search: "Хрещатик", page: 1, limit: 1);
        Assert.True(filtered.Success);
        Assert.Single(filtered.Data);
        Assert.Equal("w2", filtered.Data[0].Ref);
        Assert.Equal(1, apiCallCount);
    }

    [Fact]
    public async Task GetWarehousesAsync_PassesFindByStringAndLimit_WhenCacheIsCold()
    {
        string? requestBody = null;
        var cityRef = $"lviv-test-{Guid.NewGuid():N}";

        var handler = new DelegateHandler(async (req, ct) =>
        {
            requestBody = req.Content is not null ? await req.Content.ReadAsStringAsync(ct) : null;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"success":true,"data":[],"errors":[]}""", Encoding.UTF8, "application/json")
            };
        });

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var client = CreateClient(handler, memoryCache);

        var result = await client.GetWarehousesAsync(cityRef, search: "25", page: 2, limit: 50);

        Assert.True(result.Success);
        Assert.NotNull(requestBody);

        using var doc = JsonDocument.Parse(requestBody!);
        var props = doc.RootElement.GetProperty("methodProperties");
        Assert.Equal(cityRef, props.GetProperty("CityRef").GetString());
        Assert.Equal("25", props.GetProperty("FindByString").GetString());
        Assert.Equal("2", props.GetProperty("Page").GetString());
        Assert.Equal("50", props.GetProperty("Limit").GetString());
    }

    [Fact]
    public async Task GetWarehousesAsync_DeduplicatesConcurrentRequests_AndCompletesAfterCallerCancels()
    {
        var apiCallCount = 0;
        var cityRef = $"odesa-test-{Guid.NewGuid():N}";
        var releaseResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new DelegateHandler(async (_, ct) =>
        {
            Interlocked.Increment(ref apiCallCount);
            await releaseResponse.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"success":true,"data":[{"Ref":"o1","Description":"Відділення №1"}],"errors":[]}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var client = CreateClient(handler, memoryCache);

        using var earlyCancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        // Первый клиент отваливается по своему короткому таймауту, но фоновый запрос к НП продолжает идти
        var firstCallerTask = client.GetWarehousesAsync(cityRef, cancellationToken: earlyCancelCts.Token);
        var secondCallerTask = client.GetWarehousesAsync(cityRef);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstCallerTask);

        releaseResponse.SetResult();

        var secondResult = await secondCallerTask;
        Assert.True(secondResult.Success);
        Assert.Single(secondResult.Data);
        Assert.Equal(1, apiCallCount);
    }

    [Fact]
    public async Task GetWarehousesAsync_AutomaticallyRetries_WhenNovaPoshtaReturnsToManyRequests()
    {
        var apiCallCount = 0;
        var cityRef = $"kharkiv-test-{Guid.NewGuid():N}";

        var handler = new DelegateHandler((_, _) =>
        {
            var attempt = Interlocked.Increment(ref apiCallCount);
            var json = attempt == 1
                ? """{"success":false,"data":[],"errors":["To many requests"]}"""
                : """{"success":true,"data":[{"Ref":"kh1","Description":"Відділення №1"}],"errors":[]}""";

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var client = CreateClient(handler, memoryCache);

        var result = await client.GetWarehousesAsync(cityRef);

        Assert.True(result.Success);
        Assert.Single(result.Data);
        Assert.Equal("kh1", result.Data[0].Ref);
        Assert.Equal(2, apiCallCount);
    }

    private static NovaPoshtaClient CreateClient(HttpMessageHandler handler, IMemoryCache cache)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["NovaPoshta:ApiKey"] = "test-api-key",
                ["NovaPoshta:BaseUrl"] = "https://api.novaposhta.ua/v2.0/json/",
                ["NovaPoshta:RateLimitRetryDelayMs"] = "10"
            })
            .Build();

        return new NovaPoshtaClient(
            new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(90) },
            config,
            cache,
            NullLogger<NovaPoshtaClient>.Instance);
    }

    private sealed class DelegateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            sendAsync(request, cancellationToken);
    }
}
