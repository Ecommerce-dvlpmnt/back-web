using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using EcommerceBackend.Application.DTOs.NovaPoshta;
using EcommerceBackend.Application.Interfaces;
using Microsoft.Extensions.Caching.Memory;

namespace EcommerceBackend.Application.Services;

public sealed class NovaPoshtaClient(
    HttpClient httpClient,
    IConfiguration configuration,
    IMemoryCache cache,
    ILogger<NovaPoshtaClient> logger) : INovaPoshtaClient
{
    private const string ModelName = "Address";
    private static readonly TimeSpan CitiesCacheTtl = TimeSpan.FromHours(6);
    private static readonly TimeSpan WarehousesCacheTtl = TimeSpan.FromHours(12);
    private static readonly TimeSpan WarehousesStaleTtl = TimeSpan.FromHours(48);
    private static readonly TimeSpan FilteredWarehousesCacheTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan FullCityFetchTimeout = TimeSpan.FromSeconds(90);

    private static readonly ConcurrentDictionary<string, Lazy<Task<NovaPoshtaResult<NovaPoshtaWarehouse>>>> InFlightCityFetches =
        new(StringComparer.OrdinalIgnoreCase);

    public static bool IsConfigured(IConfiguration configuration)
    {
        var value = configuration["NovaPoshta:ApiKey"] ?? configuration["NOVAPOSHTA_APIKEY"];
        return !string.IsNullOrWhiteSpace(value)
               && !value.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<NovaPoshtaResult<NovaPoshtaCity>> GetCitiesAsync(
        string search,
        CancellationToken cancellationToken = default)
    {
        var trimmed = search.Trim();
        if (trimmed.Length == 0)
        {
            return new NovaPoshtaResult<NovaPoshtaCity> { Success = true };
        }

        var cacheKey = $"novaposhta:cities:{trimmed.ToLowerInvariant()}";
        if (cache.TryGetValue(cacheKey, out NovaPoshtaResult<NovaPoshtaCity>? cached) && cached is not null)
        {
            return cached;
        }

        var request = new NovaPoshtaRequest<CitySearchProperties>(
            ApiKey,
            ModelName,
            "getCities",
            new CitySearchProperties(trimmed, "15"));

        var result = await PostAsync<NovaPoshtaCity, CitySearchProperties>(request, cancellationToken);
        if (result.Success && result.Data.Count > 0)
        {
            cache.Set(cacheKey, result, CitiesCacheTtl);
        }

        return result;
    }

    public async Task<NovaPoshtaResult<NovaPoshtaWarehouse>> GetWarehousesAsync(
        string cityRef,
        string? search = null,
        int? page = null,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedCityRef = cityRef.Trim();
        var normalizedSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var clampedLimit = limit is > 0 ? Math.Clamp(limit.Value, 1, 1000) : (int?)null;
        var clampedPage = page is > 0 ? page.Value : (clampedLimit.HasValue ? 1 : (int?)null);
        var hasFilters = normalizedSearch is not null || clampedLimit.HasValue || clampedPage.HasValue;

        var fullCacheKey = $"novaposhta:warehouses:full:{normalizedCityRef}";
        var staleCacheKey = $"novaposhta:warehouses:stale:{normalizedCityRef}";

        // 1. Якщо повний список міста вже в кеші — віддаємо миттєво (включно з локальною фільтрацією/пагінацією)
        if (cache.TryGetValue(fullCacheKey, out NovaPoshtaResult<NovaPoshtaWarehouse>? cachedFull) &&
            cachedFull is not null)
        {
            return hasFilters
                ? FilterAndPageCached(cachedFull, normalizedSearch, clampedPage, clampedLimit)
                : cachedFull;
        }

        // 2. Якщо передано search / limit / page — запитуємо тільки потрібну вибірку у Нової Пошти (швидкий запит)
        if (hasFilters)
        {
            var filterKey = $"novaposhta:warehouses:filtered:{normalizedCityRef}:q={normalizedSearch?.ToLowerInvariant()}:p={clampedPage}:l={clampedLimit}";
            if (cache.TryGetValue(filterKey, out NovaPoshtaResult<NovaPoshtaWarehouse>? cachedFiltered) &&
                cachedFiltered is not null)
            {
                return cachedFiltered;
            }

            var filteredRequest = new NovaPoshtaRequest<WarehouseQueryProperties>(
                ApiKey,
                ModelName,
                "getWarehouses",
                new WarehouseQueryProperties(
                    normalizedCityRef,
                    FindByString: normalizedSearch,
                    Page: clampedPage?.ToString(CultureInfo.InvariantCulture),
                    Limit: clampedLimit?.ToString(CultureInfo.InvariantCulture)));

            var filteredResult = await PostAsync<NovaPoshtaWarehouse, WarehouseQueryProperties>(
                filteredRequest,
                cancellationToken);

            if (filteredResult.Success)
            {
                cache.Set(filterKey, filteredResult, FilteredWarehousesCacheTtl);
            }

            return filteredResult;
        }

        // 3. Повний список відділень міста: дедуплікація одночасних запитів + незалежний таймаут,
        // щоб навіть якщо клієнт відвалиться раніше, фоновий запит до Нової Пошти завершився і поклав місто в кеш.
        var lazyFetch = InFlightCityFetches.GetOrAdd(
            normalizedCityRef,
            key => new Lazy<Task<NovaPoshtaResult<NovaPoshtaWarehouse>>>(
                () => FetchAndCacheFullCityAsync(key, fullCacheKey, staleCacheKey),
                LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            return await lazyFetch.Value.WaitAsync(cancellationToken);
        }
        finally
        {
            if (lazyFetch.Value.IsCompleted)
            {
                InFlightCityFetches.TryRemove(KeyValuePair.Create(normalizedCityRef, lazyFetch));
            }
        }
    }

    private async Task<NovaPoshtaResult<NovaPoshtaWarehouse>> FetchAndCacheFullCityAsync(
        string normalizedCityRef,
        string fullCacheKey,
        string staleCacheKey)
    {
        using var timeoutCts = new CancellationTokenSource(FullCityFetchTimeout);

        var request = new NovaPoshtaRequest<WarehouseQueryProperties>(
            ApiKey,
            ModelName,
            "getWarehouses",
            new WarehouseQueryProperties(normalizedCityRef));

        var result = await PostAsync<NovaPoshtaWarehouse, WarehouseQueryProperties>(
            request,
            timeoutCts.Token,
            swallowCancellationAsError: true);

        if (result.Success)
        {
            cache.Set(fullCacheKey, result, WarehousesCacheTtl);
            cache.Set(staleCacheKey, result, WarehousesStaleTtl);
            return result;
        }

        if (cache.TryGetValue(staleCacheKey, out NovaPoshtaResult<NovaPoshtaWarehouse>? staleResult) &&
            staleResult is { Success: true, Data.Count: > 0 })
        {
            logger.LogInformation(
                "Повертаємо збережену копію відділень з кешу для міста {CityRef} ({Count} точок) через повільну відповідь Нової Пошти.",
                normalizedCityRef,
                staleResult.Data.Count);
            return staleResult;
        }

        return result;
    }

    private static NovaPoshtaResult<NovaPoshtaWarehouse> FilterAndPageCached(
        NovaPoshtaResult<NovaPoshtaWarehouse> source,
        string? search,
        int? page,
        int? limit)
    {
        IEnumerable<NovaPoshtaWarehouse> query = source.Data;

        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(w =>
                w.Description.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (w.ShortAddress is not null && w.ShortAddress.Contains(search, StringComparison.OrdinalIgnoreCase)) ||
                (w.Number is not null && w.Number.Equals(search, StringComparison.OrdinalIgnoreCase)) ||
                (w.Number is not null && w.Number.StartsWith(search, StringComparison.OrdinalIgnoreCase)));
        }

        if (limit is > 0)
        {
            var skip = ((page ?? 1) - 1) * limit.Value;
            query = query.Skip(skip).Take(limit.Value);
        }

        return new NovaPoshtaResult<NovaPoshtaWarehouse>
        {
            Success = true,
            Data = query.ToList()
        };
    }

    private string BaseUrl =>
        configuration["NovaPoshta:BaseUrl"]
        ?? configuration["NOVAPOSHTA_BASEURL"]
        ?? "https://api.novaposhta.ua/v2.0/json/";

    private string ApiKey
    {
        get
        {
            var value = configuration["NovaPoshta:ApiKey"]
                ?? configuration["NOVAPOSHTA_APIKEY"];
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidOperationException(
                    "Налаштування 'NovaPoshta:ApiKey' не задане. Вкажіть ключ у файлі конфігурації або змінній середовища 'NovaPoshta__ApiKey' чи 'NOVAPOSHTA_APIKEY'.");
            }

            return value;
        }
    }

    private async Task<NovaPoshtaResult<T>> PostAsync<T, TProperties>(
        NovaPoshtaRequest<TProperties> request,
        CancellationToken cancellationToken,
        bool swallowCancellationAsError = false)
    {
        const int maxRateLimitRetries = 2;
        var baseDelayMs = Math.Clamp(configuration.GetValue("NovaPoshta:RateLimitRetryDelayMs", 1200), 10, 10000);

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var response = await httpClient.PostAsJsonAsync(
                    BaseUrl,
                    request,
                    cancellationToken);

                if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < maxRateLimitRetries)
                {
                    var delay = TimeSpan.FromMilliseconds(baseDelayMs * (attempt + 1));
                    logger.LogDebug(
                        "Нова Пошта повернула HTTP 429 для {Method}. Повторна спроба {Attempt}/{Max} через {DelayMs} мс.",
                        request.CalledMethod,
                        attempt + 1,
                        maxRateLimitRetries,
                        (int)delay.TotalMilliseconds);
                    await Task.Delay(delay, cancellationToken);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    logger.LogWarning(
                        "Нова Пошта повернула HTTP {StatusCode} для {Method}.",
                        (int)response.StatusCode,
                        request.CalledMethod);

                    return new NovaPoshtaResult<T>
                    {
                        Success = false,
                        Errors = ["Сервіс Нової Пошти тимчасово недоступний. Спробуйте пізніше."]
                    };
                }

                var result = await response.Content.ReadFromJsonAsync<NovaPoshtaResult<T>>(cancellationToken);
                if (result is null)
                {
                    logger.LogWarning(
                        "Нова Пошта повернула порожню відповідь для методу {Method}.",
                        request.CalledMethod);

                    return new NovaPoshtaResult<T>
                    {
                        Success = false,
                        Errors = ["Порожня відповідь Нової Пошти."]
                    };
                }

                if (!result.Success)
                {
                    if (attempt < maxRateLimitRetries && IsRateLimitedError(result.Errors))
                    {
                        var delay = TimeSpan.FromMilliseconds(baseDelayMs * (attempt + 1));
                        logger.LogDebug(
                            "Нова Пошта обмежила частоту запитів для {Method} ({Errors}). Повторна спроба {Attempt}/{Max} через {DelayMs} мс.",
                            request.CalledMethod,
                            string.Join("; ", result.Errors),
                            attempt + 1,
                            maxRateLimitRetries,
                            (int)delay.TotalMilliseconds);
                        await Task.Delay(delay, cancellationToken);
                        continue;
                    }

                    logger.LogWarning(
                        "Нова Пошта повернула помилку для методу {Method}: {Errors}.",
                        request.CalledMethod,
                        string.Join("; ", result.Errors));
                }

                return result;
            }
            catch (OperationCanceledException ex) when (!swallowCancellationAsError && cancellationToken.IsCancellationRequested)
            {
                _ = ex;
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Помилка зв'язку з API Нової Пошти для {Method}.", request.CalledMethod);
                return new NovaPoshtaResult<T>
                {
                    Success = false,
                    Errors = ["Не вдалося отримати дані від Нової Пошти. Спробуйте пізніше."]
                };
            }
        }
    }

    private static bool IsRateLimitedError(IReadOnlyCollection<string>? errors) =>
        errors is { Count: > 0 } &&
        errors.Any(e =>
            !string.IsNullOrWhiteSpace(e) &&
            (e.Contains("many requests", StringComparison.OrdinalIgnoreCase) ||
             e.Contains("rate limit", StringComparison.OrdinalIgnoreCase)));

    private sealed record NovaPoshtaRequest<TProperties>(
        [property: JsonPropertyName("apiKey")] string ApiKey,
        [property: JsonPropertyName("modelName")] string ModelName,
        [property: JsonPropertyName("calledMethod")] string CalledMethod,
        [property: JsonPropertyName("methodProperties")] TProperties MethodProperties);

    private sealed record CitySearchProperties(
        [property: JsonPropertyName("FindByString")] string FindByString,
        [property: JsonPropertyName("Limit")] string Limit);

    private sealed record WarehouseQueryProperties(
        [property: JsonPropertyName("CityRef")] string CityRef,
        [property: JsonPropertyName("FindByString")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? FindByString = null,
        [property: JsonPropertyName("Page")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? Page = null,
        [property: JsonPropertyName("Limit")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? Limit = null);
}
