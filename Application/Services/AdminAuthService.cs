using EcommerceBackend.Application.DTOs.Admin;
using EcommerceBackend.Application.Interfaces;
using EcommerceBackend.Application.Security;
using EcommerceBackend.Data;
using EcommerceBackend.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace EcommerceBackend.Application.Services;

public sealed class AdminAuthService(
    AppDbContext dbContext,
    IPasswordHasher passwordHasher,
    IJwtTokenService jwtTokenService,
    IMemoryCache? memoryCache = null) : IAdminAuthService
{
    public const string AuthStateCachePrefix = "admin:auth-state:";

    private static readonly HashSet<string> AllowedRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Admin",
        "Manager"
    };

    // Фіктивний PBKDF2-хеш (100 000 ітерацій) для захисту від перебору логінів за часом відповіді (timing attack)
    private const string DummyPasswordHash =
        "100000.AAAAAAAAAAAAAAAAAAAAAA==.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";

    public async Task<AdminLoginResponse> LoginAsync(
        AdminLoginRequest request,
        CancellationToken ct = default)
    {
        var username = request.Username.Trim().ToLowerInvariant();
        var admin = await dbContext.Admins
            .FirstOrDefaultAsync(a => a.Username.ToLower() == username, ct);

        if (admin is null)
        {
            _ = passwordHasher.VerifyPassword(request.Password, DummyPasswordHash);
            throw new UnauthorizedAccessException("Невірний логін або пароль.");
        }

        if (!passwordHasher.VerifyPassword(request.Password, admin.PasswordHash))
        {
            throw new UnauthorizedAccessException("Невірний логін або пароль.");
        }

        if (!admin.IsActive)
        {
            throw new UnauthorizedAccessException("Обліковий запис адміністратора деактивовано.");
        }

        var (token, expiresAt) = jwtTokenService.GenerateToken(admin);

        return new AdminLoginResponse(
            Token: token,
            TokenType: "Bearer",
            ExpiresAt: expiresAt,
            Admin: ToDto(admin));
    }

    public async Task<AdminResponse?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var admin = await dbContext.Admins.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        return admin is null ? null : ToDto(admin);
    }

    public async Task<AdminResponse> CreateAsync(
        CreateAdminRequest request,
        CancellationToken ct = default)
    {
        var username = request.Username.Trim();
        var exists = await dbContext.Admins.AnyAsync(a => a.Username.ToLower() == username.ToLower(), ct);
        if (exists)
        {
            throw new InvalidOperationException($"Адміністратор з нікнеймом '{request.Username}' вже існує.");
        }

        var requestedRole = string.IsNullOrWhiteSpace(request.Role) ? "Admin" : request.Role.Trim();
        if (!AllowedRoles.Contains(requestedRole))
        {
            throw new ArgumentException($"Непідтримувана роль '{requestedRole}'. Дозволені ролі: Admin, Manager.", nameof(request));
        }

        var normalizedRole = string.Equals(requestedRole, "Admin", StringComparison.OrdinalIgnoreCase)
            ? "Admin"
            : "Manager";

        var now = DateTime.UtcNow;
        var admin = new Admin
        {
            Id = Guid.NewGuid(),
            Username = username,
            Name = string.IsNullOrWhiteSpace(request.Name) ? username : request.Name.Trim(),
            Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim().ToLowerInvariant(),
            PasswordHash = passwordHasher.HashPassword(request.Password),
            Role = normalizedRole,
            TelegramId = request.TelegramId,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        dbContext.Admins.Add(admin);
        await dbContext.SaveChangesAsync(ct);

        return ToDto(admin);
    }

    public async Task<IReadOnlyList<AdminResponse>> GetAllAsync(CancellationToken ct = default)
    {
        var admins = await dbContext.Admins
            .AsNoTracking()
            .OrderBy(a => a.Username)
            .ToListAsync(ct);

        return admins.Select(ToDto).ToList();
    }

    public async Task ChangePasswordAsync(
        Guid adminId,
        UpdateAdminPasswordRequest request,
        CancellationToken ct = default)
    {
        var admin = await dbContext.Admins.FirstOrDefaultAsync(a => a.Id == adminId, ct);
        if (admin is null)
        {
            throw new KeyNotFoundException("Адміністратора не знайдено.");
        }

        if (!passwordHasher.VerifyPassword(request.CurrentPassword, admin.PasswordHash))
        {
            throw new UnauthorizedAccessException("Поточний пароль вказано невірно.");
        }

        admin.PasswordHash = passwordHasher.HashPassword(request.NewPassword);
        admin.UpdatedAt = DateTime.UtcNow;

        await dbContext.SaveChangesAsync(ct);
        memoryCache?.Remove($"{AuthStateCachePrefix}{adminId:N}");
    }

    public async Task DeleteAsync(Guid id, Guid currentAdminId, CancellationToken ct = default)
    {
        if (id == currentAdminId)
        {
            throw new InvalidOperationException("Не можна видалити власний обліковий запис.");
        }

        var admin = await dbContext.Admins.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (admin is null)
        {
            throw new KeyNotFoundException($"Адміністратора з ID '{id}' не знайдено.");
        }

        if (admin.Role == "Admin")
        {
            var adminCount = await dbContext.Admins.CountAsync(a => a.Role == "Admin", ct);
            if (adminCount <= 1)
            {
                throw new InvalidOperationException("Не можна видалити останнього адміністратора в системі.");
            }
        }

        dbContext.Admins.Remove(admin);
        await dbContext.SaveChangesAsync(ct);
        memoryCache?.Remove($"{AuthStateCachePrefix}{id:N}");
    }

    private static AdminResponse ToDto(Admin admin) => new(
        Id: admin.Id,
        Username: admin.Username,
        Name: admin.Name,
        Email: admin.Email,
        Role: admin.Role,
        TelegramId: admin.TelegramId,
        IsActive: admin.IsActive,
        CreatedAt: admin.CreatedAt);
}
