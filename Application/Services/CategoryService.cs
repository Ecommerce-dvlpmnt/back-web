using System.Text.Json;
using EcommerceBackend.Application.DTOs.Categories;
using EcommerceBackend.Application.Interfaces;
using EcommerceBackend.Domain.Entities;
using Microsoft.Extensions.Caching.Memory;

namespace EcommerceBackend.Application.Services;

public sealed class CategoryService(
    ICategoryRepository categoryRepository,
    IMemoryCache? memoryCache = null,
    ICatalogCacheInvalidator? cacheInvalidator = null) : ICategoryService
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);

    public async Task<IReadOnlyList<CategoryDto>> GetAllAsync(
        bool? onlyActive,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = $"catalog:categories:list:{onlyActive ?? true}";
        if (memoryCache != null && memoryCache.TryGetValue(cacheKey, out IReadOnlyList<CategoryDto>? cached) && cached != null)
        {
            return cached;
        }

        var categories = await categoryRepository.GetAllAsync(onlyActive, cancellationToken);
        var result = categories.Select(MapToDto).ToList();

        if (memoryCache != null && cacheInvalidator != null)
        {
            var options = new MemoryCacheEntryOptions()
                .SetAbsoluteExpiration(CacheDuration)
                .AddExpirationToken(cacheInvalidator.GetChangeToken());
            memoryCache.Set(cacheKey, result, options);
        }

        return result;
    }

    public async Task<CategoryDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var cacheKey = $"catalog:categories:id:{id}";
        if (memoryCache != null && memoryCache.TryGetValue(cacheKey, out CategoryDto? cached))
        {
            return cached;
        }

        var category = await categoryRepository.GetByIdAsync(id, cancellationToken);
        if (category is null)
            return null;

        var dto = MapToDto(category);

        if (memoryCache != null && cacheInvalidator != null)
        {
            var options = new MemoryCacheEntryOptions()
                .SetAbsoluteExpiration(CacheDuration)
                .AddExpirationToken(cacheInvalidator.GetChangeToken());
            memoryCache.Set(cacheKey, dto, options);
        }

        return dto;
    }

    public async Task<CategoryDto?> GetBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        var cleanSlug = slug.Trim().ToLowerInvariant();
        var cacheKey = $"catalog:categories:slug:{cleanSlug}";
        if (memoryCache != null && memoryCache.TryGetValue(cacheKey, out CategoryDto? cached))
        {
            return cached;
        }

        var category = await categoryRepository.GetBySlugAsync(slug, cancellationToken);
        if (category is null)
            return null;

        var dto = MapToDto(category);

        if (memoryCache != null && cacheInvalidator != null)
        {
            var options = new MemoryCacheEntryOptions()
                .SetAbsoluteExpiration(CacheDuration)
                .AddExpirationToken(cacheInvalidator.GetChangeToken());
            memoryCache.Set(cacheKey, dto, options);
        }

        return dto;
    }

    public async Task<CategoryDto> CreateAsync(CreateCategoryDto request, CancellationToken cancellationToken = default)
    {
        await EnsureUniqueAsync(request.Slug, null, cancellationToken);

        var category = new Category
        {
            Id = Guid.NewGuid(),
            Name = request.Name,
            Slug = request.Slug,
            ParentId = request.ParentId,
            SortOrder = request.SortOrder,
            IsActive = request.IsActive,
            FilterSchema = NormalizeFilterSchema(request.FilterSchema),
            MetaTitle = request.MetaTitle,
            MetaDescription = request.MetaDescription
        };

        var created = await categoryRepository.CreateAsync(category, cancellationToken);
        cacheInvalidator?.InvalidateAll();
        return MapToDto(created);
    }

    public async Task<CategoryDto?> UpdateAsync(
        Guid id,
        UpdateCategoryDto request,
        CancellationToken cancellationToken = default)
    {
        await EnsureUniqueAsync(request.Slug, id, cancellationToken);
        var category = await categoryRepository.GetByIdAsync(id, cancellationToken);
        if (category is null)
            return null;

        if (request.ParentId.HasValue)
        {
            await EnsureValidParentHierarchyAsync(id, request.ParentId.Value, cancellationToken);
        }

        category.Name = request.Name;
        category.Slug = request.Slug;
        category.ParentId = request.ParentId;
        category.SortOrder = request.SortOrder;
        category.IsActive = request.IsActive;
        category.FilterSchema = NormalizeFilterSchema(request.FilterSchema);
        category.MetaTitle = request.MetaTitle;
        category.MetaDescription = request.MetaDescription;

        var updated = await categoryRepository.UpdateAsync(category, cancellationToken);
        if (updated != null)
        {
            cacheInvalidator?.InvalidateAll();
        }
        return updated is null ? null : MapToDto(updated);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (await categoryRepository.HasChildrenOrProductsAsync(id, cancellationToken))
            throw new InvalidOperationException("Категорія має підкатегорії або товари і не може бути видалена.");

        var deleted = await categoryRepository.DeleteAsync(id, cancellationToken);
        if (deleted)
        {
            cacheInvalidator?.InvalidateAll();
        }
        return deleted;
    }

    public Task<bool> ExistsBySlugAsync(
        string slug,
        Guid? excludeId = null,
        CancellationToken cancellationToken = default) =>
        categoryRepository.ExistsBySlugAsync(slug, excludeId, cancellationToken);

    private async Task EnsureValidParentHierarchyAsync(Guid categoryId, Guid parentId, CancellationToken cancellationToken)
    {
        if (categoryId == parentId)
        {
            throw new ArgumentException("Категорія не може бути батьківською для самої себе.", nameof(parentId));
        }

        var visited = new HashSet<Guid> { categoryId };
        Guid? currentParentId = parentId;

        while (currentParentId.HasValue)
        {
            if (!visited.Add(currentParentId.Value))
            {
                throw new InvalidOperationException("Виявлено циклічну залежність у батьківських категоріях.");
            }

            var parent = await categoryRepository.GetByIdAsync(currentParentId.Value, cancellationToken);
            if (parent is null)
            {
                break;
            }

            currentParentId = parent.ParentId;
        }
    }

    private async Task EnsureUniqueAsync(string slug, Guid? excludeId, CancellationToken cancellationToken)
    {
        if (await ExistsBySlugAsync(slug, excludeId, cancellationToken))
            throw new InvalidOperationException("Категорія з таким slug вже існує.");
    }

    private static string NormalizeFilterSchema(string? filterSchema)
    {
        if (string.IsNullOrWhiteSpace(filterSchema))
            return "{}";

        try
        {
            using var _ = JsonDocument.Parse(filterSchema);
            return filterSchema;
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("FilterSchema повинен містити валідний JSON (valid JSON).", nameof(filterSchema), exception);
        }
    }

    private static CategoryDto MapToDto(Category category) => new()
    {
        Id = category.Id,
        ParentId = category.ParentId,
        ParentName = category.Parent?.Name,
        Name = category.Name,
        Slug = category.Slug,
        SortOrder = category.SortOrder,
        IsActive = category.IsActive,
        FilterSchema = category.FilterSchema,
        MetaTitle = category.MetaTitle,
        MetaDescription = category.MetaDescription
    };
}
