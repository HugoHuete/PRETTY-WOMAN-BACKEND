namespace PrettyWoman.Application.DTOs.Products;

public sealed record ProductInventoryHistoryDTO(
    IEnumerable<ProductInventoryMovementDTO> Movements,
    IReadOnlyList<InventoryHistoryPresentationDTO> Presentations);

public sealed record InventoryHistoryPresentationDTO(int Id, string? Name, IReadOnlyList<InventoryHistorySizeDTO> Sizes);

public sealed record InventoryHistorySizeDTO(int Id, int SizeId, string? SizeName);
