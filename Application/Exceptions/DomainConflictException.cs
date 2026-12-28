namespace EcommerceBackend.Application.Exceptions;

/// <summary>
/// Детермінований бізнес-конфлікт домену (409 Conflict), на відміну від системних/транзієнтних InvalidOperationException (пул з'єднань БД, EF Core тощо).
/// Наслідує InvalidOperationException для повної зворотної сумісності.
/// </summary>
public sealed class DomainConflictException(string message) : InvalidOperationException(message);
