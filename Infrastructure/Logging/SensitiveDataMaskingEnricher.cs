using EcommerceBackend.Application.Security;
using Serilog.Core;
using Serilog.Events;

namespace EcommerceBackend.Infrastructure.Logging;

/// <summary>
/// Serilog Enricher, который автоматически перехватывает и маскирует чувствительные данные
/// (пароли, JWT, API-ключи, телефоны, email) во всех входящих свойствах логов перед записью в консоль и файлы.
/// </summary>
public sealed class SensitiveDataMaskingEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        foreach (var (key, value) in logEvent.Properties.ToList())
        {
            var sanitized = SanitizeValue(key, value);
            if (!ReferenceEquals(sanitized, value))
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(key, sanitized));
            }
        }
    }

    private static LogEventPropertyValue SanitizeValue(string key, LogEventPropertyValue value)
    {
        if (value is ScalarValue { Value: string stringValue })
        {
            if (DataMasking.IsSensitiveKey(key) || key.Contains("card", StringComparison.OrdinalIgnoreCase))
            {
                return new ScalarValue(DataMasking.MaskSecret(stringValue));
            }

            if (key.Contains("phone", StringComparison.OrdinalIgnoreCase))
            {
                return new ScalarValue(DataMasking.MaskPhone(stringValue));
            }

            if (key.Contains("email", StringComparison.OrdinalIgnoreCase))
            {
                return new ScalarValue(DataMasking.MaskEmail(stringValue));
            }

            return value;
        }

        if (value is StructureValue structure)
        {
            var changed = false;
            var props = new List<LogEventProperty>(structure.Properties.Count);
            foreach (var prop in structure.Properties)
            {
                var next = SanitizeValue(prop.Name, prop.Value);
                if (!ReferenceEquals(next, prop.Value))
                {
                    changed = true;
                }
                props.Add(new LogEventProperty(prop.Name, next));
            }

            return changed ? new StructureValue(props, structure.TypeTag) : value;
        }

        return value;
    }
}
