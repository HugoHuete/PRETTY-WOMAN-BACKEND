namespace PrettyWoman.Application.DTOs.Products;

public class ProductQueryDTO
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
    public ProductAvailabilityFilter? Availability { get; set; }
    public List<int> Code { get; set; } = [];
    public bool CodeDescending { get; set; }
    public List<int> ProductIds { get; set; } = [];
    public List<int> ProductVariantIds { get; set; } = [];
    public int? DiscountCampaignId { get; set; }
    public bool? IsPublishedInCatalog { get; set; }
    public int? CategoryId { get; set; }
    public int? SubcategoryId { get; set; }
    public List<int> ColorIds { get; set; } = [];
    public int? SizeId { get; set; }
}
