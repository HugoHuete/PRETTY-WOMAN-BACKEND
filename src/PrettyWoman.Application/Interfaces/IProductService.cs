using PrettyWoman.Application.Common.Models;
using PrettyWoman.Application.DTOs.Products;

namespace PrettyWoman.Application.Interfaces;

public interface IProductService
{
    Task UpdateCatalogPublicationAsync(int productId, bool isPublishedInCatalog, CancellationToken cancellationToken);
    Task<PaginatedResult<ProductDTO>> GetAllAsync(ProductQueryDTO query);
    Task<IReadOnlyList<ProductInventorySnapshotDTO>> GetInventorySnapshotAsync(CancellationToken cancellationToken);
    Task<byte[]> ExportAsync(ProductQueryDTO query);
    Task<ProductDTO> GetByIdAsync(int id);
    Task UpdatePriceAsync(int productId, int productVariantId, UpdateProductPriceDTO request);
    Task UpdatePriceForProductAsync(int productId, UpdateProductPriceDTO request);
    Task<ProductColorDTO> CreateColorAsync(SaveProductColorDTO request, CancellationToken cancellationToken);
    Task<ProductColorDTO> UpdateColorAsync(int colorId, SaveProductColorDTO request, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductColorDTO>> GetColorsAsync(CancellationToken cancellationToken);
    Task UpdatePresentationColorAsync(int productId, int presentationId, int? colorId, CancellationToken cancellationToken);
    Task UpdatePriceForPresentationAsync(int productId, int productPresentationId, UpdateProductPriceDTO request);
    Task<ProductInventoryHistoryDTO> GetInventoryHistoryAsync(int productId, CancellationToken cancellationToken);
    Task<IEnumerable<ProductInventoryMovementDTO>> GetInventoryMovementsAsync(int productId, int? productVariantId = null);
}
