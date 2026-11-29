using Npgsql;

namespace EcommerceBackend.Application.Security;

/// <summary>
/// Хелпер для безопасного получения и парсинга строки подключения к базе данных из конфигурации или переменных окружения.
/// Поддерживает как стандартный формат Npgsql, так и формат URI облачных провайдеров (DATABASE_URL=postgres://...).
/// </summary>
public static class DatabaseConnectionHelper
{
    public static string ResolveConnectionString(IConfiguration configuration)
    {
        // 1. Проверяем переменную DATABASE_URL (стандарт для Railway, Docker, Render, Heroku)
        var connectionString = configuration["DATABASE_URL"]
            ?? Environment.GetEnvironmentVariable("DATABASE_URL");

        // 2. Если не найдено, проверяем ConnectionStrings:Default в конфигурации (включая ConnectionStrings__Default в env vars)
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = configuration.GetConnectionString("Default");
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Рядок підключення до бази даних не знайдено. " +
                "Вкажіть 'ConnectionStrings:Default' в appsettings або задайте змінну оточення " +
                "'ConnectionStrings__Default' або 'DATABASE_URL'.");
        }

        // Если передан URI вида postgres://user:password@host:port/database, преобразуем в Npgsql-формат
        if (connectionString.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
            connectionString.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return ApplyPoolerAndLimitSettings(ConvertPostgresUriToConnectionString(connectionString));
        }

        return ApplyPoolerAndLimitSettings(connectionString);
    }

    /// <summary>
    /// Автоматически применяет оптимизации для Transaction Pooler (порт 6543)
    /// и безопасные лимиты пула соединений Npgsql для работы с облачной PostgreSQL (Supabase / Neon / Railway).
    /// </summary>
    public static string ApplyPoolerAndLimitSettings(string rawConnectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(rawConnectionString);

        // Всегда отключаем GSS для облачных БД
        builder.GssEncryptionMode = GssEncryptionMode.Disable;

        // Если порт 6543 (Supabase / PgBouncer Transaction Pooler)
        if (builder.Port == 6543)
        {
            // Transaction Pooler не поддерживает сессионный DISCARD ALL и серверный prepare
            builder.NoResetOnClose = true;
            builder.MaxAutoPrepare = 0;
        }

        // Защита от исчерпания серверных подключений: разумные лимиты пула Npgsql
        if (builder.MaxPoolSize == 100) // 100 — дефолт Npgsql
        {
            builder.MaxPoolSize = 25;
        }

        if (builder.MinPoolSize < 0)
        {
            builder.MinPoolSize = 0;
        }

        // Тайм-ауты простоя соединений (закрывать висящие соединения через 60 сек)
        builder.ConnectionIdleLifetime = 60;
        builder.ConnectionPruningInterval = 10;
        builder.Timeout = 15;
        builder.CommandTimeout = 30;

        return builder.ConnectionString;
    }

    /// <summary>
    /// Парсит URI вида postgres://user:password@host:port/database?sslmode=require в строку Npgsql.
    /// </summary>
    public static string ConvertPostgresUriToConnectionString(string postgresUri)
    {
        var uri = new Uri(postgresUri);
        var userInfo = uri.UserInfo.Split(':', 2);
        var username = userInfo.Length > 0 ? Uri.UnescapeDataString(userInfo[0]) : string.Empty;
        var password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty;
        var host = uri.Host;
        var port = uri.Port > 0 ? uri.Port : 5432;
        var database = uri.AbsolutePath.TrimStart('/');

        var sslMode = SslMode.Require;
        if (host.EndsWith(".railway.internal", StringComparison.OrdinalIgnoreCase) ||
            host is "localhost" or "127.0.0.1")
        {
            sslMode = SslMode.Prefer;
        }

        if (!string.IsNullOrWhiteSpace(uri.Query))
        {
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            var ssl = query["sslmode"];
            if (string.Equals(ssl, "disable", StringComparison.OrdinalIgnoreCase))
                sslMode = SslMode.Disable;
            else if (string.Equals(ssl, "prefer", StringComparison.OrdinalIgnoreCase))
                sslMode = SslMode.Prefer;
            else if (string.Equals(ssl, "allow", StringComparison.OrdinalIgnoreCase))
                sslMode = SslMode.Allow;
            else if (string.Equals(ssl, "require", StringComparison.OrdinalIgnoreCase))
                sslMode = SslMode.Require;
        }

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = port,
            Database = database,
            Username = username,
            Password = password,
            SslMode = sslMode,
            GssEncryptionMode = GssEncryptionMode.Disable,
            Pooling = true
        };

        return builder.ConnectionString;
    }
}
