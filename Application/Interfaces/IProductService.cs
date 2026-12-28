using EcommerceBackend.Application.DTOs.Products;
using Microsoft.AspNetCore.Http;

namespace EcommerceBackend.Application.Interfaces;

public interface IProductService
{
    Task<PagedResult<ProductDto>> GetAllAsync(ProductQueryParameters query, CancellationToken cancellationToken = default);
    Task<PagedResult<PublicProductDto>> GetPublicAllAsync(ProductQueryParameters query, CancellationToken cancellationToken = default);
    Task<ProductDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<PublicProductDto?> GetPublicByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<ProductDto?> GetBySlugAsync(string slug, CancellationToken cancellationToken = default);
    Task<ProductDto?> GetBySkuAsync(string sku, CancellationToken cancellationToken = default) => Task.FromResult<ProductDto?>(null);
    Task<ProductDto?> UpdatePricesAsync(Guid id, UpdateProductPricesDto request, CancellationToken cancellationToken = default) => Task.FromResult<ProductDto?>(null);
    Task<PublicProductDto?> GetPublicBySlugAsync(string slug, CancellationToken cancellationToken = default);
    Task<ProductDto> CreateAsync(CreateProductDto product, CancellationToken cancellationToken = default);
    Task<ProductDto?> UpdateAsync(Guid id, UpdateProductDto product, CancellationToken cancellationToken = default);
    Task<ProductDto?> UpdateStatusAsync(Guid id, bool isActive, CancellationToken cancellationToken = default);
    Task<ProductDto> UploadImageToProductAsync(
        Guid productId,
        IFormFile file,
        bool isMainImage,
        CancellationToken cancellationToken);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task<bool> SoftDeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task<bool> UpdateStockAsync(Guid id, int stock, CancellationToken cancellationToken = default);
    Task<bool> ExistsBySkuOrSlugAsync(string sku, string slug, Guid? excludeId = null, CancellationToken cancellationToken = default);
}
