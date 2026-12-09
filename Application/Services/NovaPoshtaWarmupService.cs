using EcommerceBackend.Application.Interfaces;

namespace EcommerceBackend.Application.Services;

/// <summary>
/// Фоновий прогрів кешу відділень Нової Пошти для найбільших міст України (Київ, Харків, Одеса, Дніпро, Львів тощо),
/// де API Нової Пошти може відповідати 30–60 секунд через велику кількість відділень і поштоматів (5000–8500+).
/// Не звертається до бази даних PostgreSQL.
/// </summary>
public sealed class NovaPoshtaWarmupService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<NovaPoshtaWarmupService> logger) : BackgroundService
{
    private static readonly string[] MajorCities =
    [
        "Київ",
        "Харків",
        "Одеса",
        "Дніпро",
        "Львів",
        "Запоріжжя",
        "Вінниця"
    ];

    private static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan BetweenCallsDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan BetweenCitiesDelay = TimeSpan.FromMilliseconds(2500);
    private static readonly TimeSpan CityRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("NovaPoshta:WarmupEnabled", true) ||
            !NovaPoshtaClient.IsConfigured(configuration))
        {
            return;
        }

        try
        {
            await Task.Delay(InitialDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await WarmupMajorCitiesAsync(stoppingToken);

        using var timer = new PeriodicTimer(RefreshInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await WarmupMajorCitiesAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Graceful shutdown
        }
    }

    private async Task WarmupMajorCitiesAsync(CancellationToken stoppingToken)
    {
        for (var index = 0; index < MajorCities.Length; index++)
        {
            if (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            var cityName = MajorCities[index];
            if (index > 0)
            {
                try
                {
                    await Task.Delay(BetweenCitiesDelay, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }

            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var client = scope.ServiceProvider.GetRequiredService<INovaPoshtaClient>();

                var citiesResult = await client.GetCitiesAsync(cityName, stoppingToken);
                if (!citiesResult.Success || citiesResult.Data.Count == 0)
                {
                    continue;
                }

                var matchedCity = citiesResult.Data.FirstOrDefault(c =>
                        string.Equals(c.Description.Trim(), cityName, StringComparison.OrdinalIgnoreCase))
                    ?? citiesResult.Data[0];

                await Task.Delay(BetweenCallsDelay, stoppingToken);

                var warehousesResult = await client.GetWarehousesAsync(
                    matchedCity.Ref,
                    cancellationToken: stoppingToken);

                if (!warehousesResult.Success)
                {
                    await Task.Delay(CityRetryDelay, stoppingToken);
                    warehousesResult = await client.GetWarehousesAsync(
                        matchedCity.Ref,
                        cancellationToken: stoppingToken);
                }

                if (warehousesResult.Success)
                {
                    logger.LogInformation(
                        "Кеш відділень Нової Пошти прогріто для міста '{City}' ({Count} точок).",
                        matchedCity.Description,
                        warehousesResult.Data.Count);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Не вдалося прогріти кеш Нової Пошти для міста '{City}'.", cityName);
            }
        }
    }
}
