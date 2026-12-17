namespace PrettyWoman.Application.DTOs.Sales;

public class ReplaceSaleProductsDTO
{
    public string? SelectionVersion { get; set; }
    public List<CreateSaleSelectionProductDTO> SelectionTargets { get; set; } = [];
    public List<ReplaceSaleProductDTO> ProductVariants { get; set; } = [];
}

