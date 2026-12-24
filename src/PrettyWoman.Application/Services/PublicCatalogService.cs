using Microsoft.EntityFrameworkCore;
using PrettyWoman.Application.DTOs.PublicCatalog;
using PrettyWoman.Application.Interfaces;
using PrettyWoman.Domain.Entities;
using PrettyWoman.Domain.Enums;

namespace PrettyWoman.Application.Services;

public sealed class PublicCatalogService(IApplicationDbContext context, IMediaUrlResolver media)
{
    public const int NewCollectionLimit = 60;

    public async Task<IReadOnlyList<CatalogProductDTO>> NewCollectionAsync(CatalogQueryDTO request, CancellationToken cancellationToken)
    {
        var sizeIds = FilterIds(request.SizeIds, request.SizeId);
        var products = await WithImages(WithVariants(FilterCategories(context.Products.AsNoTracking()
            .Where(product => product.IsPublishedInCatalog && product.ProductPresentations.Any(presentation =>
                presentation.NewCollectionOrder != null && presentation.ProductVariants.Any(variant => variant.AvailableQuantity > 0))), request)))
            .ToListAsync(cancellationToken);
        var now = DateTime.UtcNow;
        var items = products.SelectMany(product => product.ProductPresentations
                .Where(presentation => presentation.NewCollectionOrder != null)
                .Select(presentation => (Product: product, Presentation: presentation, Variants: presentation.ProductVariants
                    .Where(variant => variant.AvailableQuantity > 0 && (sizeIds.Length == 0 || sizeIds.Contains(variant.SizeId)))
                    .Select(variant => PriceVariant(product, presentation, variant, now))
                    .Where(variant => !request.OnSale || variant.FinalPrice < variant.OriginalPrice).ToArray())))
            .Where(row => row.Variants.Length > 0)
            .OrderBy(row => row.Presentation.NewCollectionOrder).ThenBy(row => row.Presentation.Id)
            .Select(row => Summarize(row.Product, row.Variants, ReadImages(row.Product)));
        return request.Sort switch
        {
            "priceAsc" => items.OrderBy(item => item.FinalPrice).ToArray(),
            "priceDesc" => items.OrderByDescending(item => item.FinalPrice).ToArray(),
            _ => items.ToArray()
        };
    }

    public async Task<IReadOnlyList<CatalogProductDTO>> RecommendationsAsync(
        int[] presentationIds, CancellationToken cancellationToken)
    {
        var products = await WithImages(WithVariants(context.Products.AsNoTracking()
            .Where(product => product.IsPublishedInCatalog && product.ProductPresentations.Any(presentation =>
                presentationIds.Contains(presentation.Id) &&
                presentation.ProductVariants.Any(variant => variant.AvailableQuantity > 0)))))
            .ToListAsync(cancellationToken);
        var now = DateTime.UtcNow;
        var items = new Dictionary<int, CatalogProductDTO>();
        foreach (var product in products)
        {
            var images = ReadImages(product);
            foreach (var presentation in product.ProductPresentations.Where(item => presentationIds.Contains(item.Id)))
            {
                var variants = presentation.ProductVariants.Where(variant => variant.AvailableQuantity > 0)
                    .Select(variant => PriceVariant(product, presentation, variant, now)).ToArray();
                if (variants.Length > 0)
                {
                    items.Add(presentation.Id, Summarize(product, variants, images));
                }
            }
        }

        return presentationIds.Where(items.ContainsKey).Select(id => items[id]).ToArray();
    }

    public async Task<IReadOnlyList<CollectionPresentationDTO>> CollectionPresentationsAsync(
        string? search, CancellationToken cancellationToken)
    {
        var query = context.ProductPresentations.AsNoTracking().Where(presentation => presentation.Product != null);
        if (search is null)
            query = query.Where(presentation => presentation.NewCollectionOrder != null)
                .OrderBy(presentation => presentation.NewCollectionOrder).ThenBy(presentation => presentation.Id);
        else
        {
            var term = search.Trim().ToLowerInvariant();
            var isCode = int.TryParse(term, out var code);
            query = query.Where(presentation => presentation.Product!.IsPublishedInCatalog &&
                    ((isCode && presentation.Product.Code == code) || presentation.Product.Name.ToLower().Contains(term)))
                .OrderByDescending(presentation => presentation.Product!.Code).ThenBy(presentation => presentation.Id)
                .Take(40);
        }

        var presentations = await query.Include(presentation => presentation.Product!)
            .ThenInclude(product => product.ProductImages).ThenInclude(image => image.MediaAsset)
            .ThenInclude(asset => asset!.Variants).AsSplitQuery().ToListAsync(cancellationToken);
        return presentations.Select(presentation =>
        {
            var product = presentation.Product!;
            var images = ReadImages(product);
            var image = images.FirstOrDefault(image => image.PresentationId == presentation.Id)
                ?? images.FirstOrDefault(image => image.PresentationId is null);
            return new CollectionPresentationDTO(presentation.Id, product.Code, product.Name, presentation.Name, image?.Url);
        }).ToArray();
    }

    public async Task<bool> SaveNewCollectionAsync(int[] ids, CancellationToken cancellationToken)
    {
        if (ids.Length > NewCollectionLimit || ids.Distinct().Count() != ids.Length)
            return false;

        await using var transaction = await context.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
        var presentations = await context.ProductPresentations.Where(presentation =>
            presentation.NewCollectionOrder != null || ids.Contains(presentation.Id)).ToListAsync(cancellationToken);
        var positions = ids.Select((id, index) => (id, index)).ToDictionary(item => item.id, item => item.index);
        if (presentations.Count(presentation => positions.ContainsKey(presentation.Id)) != ids.Length)
            return false;

        foreach (var presentation in presentations)
            presentation.NewCollectionOrder = positions.TryGetValue(presentation.Id, out var index) ? index : null;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<CatalogPageDTO> ListAsync(CatalogQueryDTO request, CancellationToken cancellationToken = default)
    {
        var page = Math.Clamp(request.Page, 1, 100_000);
        var pageSize = Math.Clamp(request.PageSize, 1, 60);
        var sizeIds = FilterIds(request.SizeIds, request.SizeId);
        var candidates = FilterCategories(context.Products.AsNoTracking()
            .Where(product => product.IsPublishedInCatalog && product.ProductVariants.Any(variant =>
                variant.AvailableQuantity > 0 && (sizeIds.Length == 0 || sizeIds.Contains(variant.SizeId)))), request);

        var now = DateTime.UtcNow;
        if (!request.OnSale && request.Sort is not ("priceAsc" or "priceDesc"))
        {
            var count = await candidates.CountAsync(cancellationToken);
            var newest = await WithImages(WithVariants(candidates.OrderByDescending(product => product.Code)
                .ThenByDescending(product => product.Id).Skip((page - 1) * pageSize).Take(pageSize)))
                .ToListAsync(cancellationToken);
            return new(newest.Select(product => (Product: product, Variants: MatchingVariants(product, sizeIds, request.OnSale, now)))
                .Where(row => row.Variants.Length > 0)
                .Select(row => Summarize(row.Product, row.Variants, ReadImages(row.Product)))
                .ToArray(), count, page, pageSize);
        }

        // Filtrar y ordenar en SQL antes de cargar las colecciones de la página.
        var pricedVariants =
            from variant in context.ProductVariants.AsNoTracking()
            join product in candidates on variant.ProductId equals product.Id
            where variant.AvailableQuantity > 0 && (sizeIds.Length == 0 || sizeIds.Contains(variant.SizeId))
            let discount = (from target in context.DiscountCampaignProducts
                where (target.ProductPresentationId == variant.ProductPresentationId || target.ProductId == variant.ProductId) &&
                      target.DiscountCampaign != null && target.DiscountCampaign.CancelledAt == null &&
                      target.DiscountCampaign.StartDate <= now && target.DiscountCampaign.EndDate >= now
                let raw = target.DiscountTypeId == (int)DiscountTypeOption.FixedAmount ? variant.SalePrice - target.DiscountValue :
                          target.DiscountTypeId == (int)DiscountTypeOption.Percentage ? variant.SalePrice * (1 - target.DiscountValue / 100) :
                          target.DiscountTypeId == (int)DiscountTypeOption.FixedPrice ? target.DiscountValue : variant.SalePrice
                let price = Math.Floor(Math.Max(0m, raw) * 100m + 0.5m) / 100m
                where price < variant.SalePrice
                orderby target.ProductPresentationId != null descending, price, target.DiscountCampaignId
                select (decimal?)price).FirstOrDefault()
            select new { product.Id, product.Code, OriginalPrice = variant.SalePrice, FinalPrice = discount ?? variant.SalePrice };

        if (request.OnSale)
            pricedVariants = pricedVariants.Where(variant => variant.FinalPrice < variant.OriginalPrice);

        var grouped = pricedVariants.GroupBy(variant => new { variant.Id, variant.Code })
            .Select(group => new { group.Key.Id, group.Key.Code, FinalPrice = group.Min(variant => variant.FinalPrice) });
        var countFiltered = await grouped.CountAsync(cancellationToken);
        var ordered = request.Sort switch
        {
            "priceAsc" => grouped.OrderBy(product => product.FinalPrice).ThenByDescending(product => product.Code),
            "priceDesc" => grouped.OrderByDescending(product => product.FinalPrice).ThenByDescending(product => product.Code),
            _ => grouped.OrderByDescending(product => product.Code)
        };
        var pageIds = await ordered.ThenByDescending(product => product.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).Select(product => product.Id).ToArrayAsync(cancellationToken);
        var pageProducts = await WithImages(WithVariants(context.Products.AsNoTracking().Where(product => pageIds.Contains(product.Id))))
            .ToListAsync(cancellationToken);
        var productsById = pageProducts.ToDictionary(product => product.Id);
        // El inventario o los descuentos pueden cambiar después de seleccionar la página.
        var items = new List<CatalogProductDTO>(pageIds.Length);
        foreach (var id in pageIds)
        {
            if (!productsById.TryGetValue(id, out var product))
                continue;

            var variants = MatchingVariants(product, sizeIds, request.OnSale, now);
            if (variants.Length > 0)
                items.Add(Summarize(product, variants, ReadImages(product)));
        }
        return new(items, countFiltered, page, pageSize);
    }

    public async Task<CatalogDetailDTO?> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        var product = await WithImages(WithVariants(context.Products.AsNoTracking().Where(product => product.Id == id && product.IsPublishedInCatalog &&
            product.ProductVariants.Any(variant => variant.ReceivedQuantity > 0 || variant.AvailableQuantity > 0))))
            .SingleOrDefaultAsync(cancellationToken);
        if (product is null)
            return null;

        var variants = ReadVariants(product, DateTime.UtcNow).ToArray();
        var availablePresentations = variants.Where(variant => variant.MaxQuantity > 0)
            .Select(variant => variant.PresentationId).ToHashSet();
        var images = ReadImages(product).Where(image =>
            image.PresentationId is null || availablePresentations.Contains(image.PresentationId.Value)).ToArray();
        return new(product.Id, product.Code, product.Name, availablePresentations.Count == 0, images, variants);
    }

    public async Task<CatalogFiltersDTO> FiltersAsync(CancellationToken cancellationToken = default)
    {
        var stockedSubcategories = await context.Subcategories.AsNoTracking()
            .Where(subcategory => subcategory.Products.Any(product => product.IsPublishedInCatalog &&
                product.ProductVariants.Any(variant => variant.AvailableQuantity > 0)))
            .OrderBy(subcategory => subcategory.Category!.Name).ThenBy(subcategory => subcategory.Name)
            .Select(subcategory => new
            {
                subcategory.CategoryId,
                CategoryName = subcategory.Category!.Name,
                subcategory.Id,
                subcategory.Name
            })
            .ToListAsync(cancellationToken);
        var categories = stockedSubcategories.GroupBy(subcategory => new { subcategory.CategoryId, subcategory.CategoryName })
            .Select(group => new CatalogCategoryDTO(group.Key.CategoryId, group.Key.CategoryName,
                group.Select(subcategory => new CatalogOptionDTO(subcategory.Id, subcategory.Name)).ToArray()))
            .ToArray();
        var sizes = await context.Sizes.AsNoTracking()
            .Where(size => context.ProductVariants.Any(variant => variant.SizeId == size.Id &&
                variant.AvailableQuantity > 0 && variant.Product != null && variant.Product.IsPublishedInCatalog))
            .OrderBy(size => size.SizeGroupId).ThenBy(size => size.DisplayOrder)
            .ThenBy(size => size.Name).ThenBy(size => size.Id)
            .Select(size => new
            {
                size.SizeGroupId,
                GroupName = size.SizeGroup!.Name,
                Option = new CatalogOptionDTO(size.Id, size.Name)
            }).ToListAsync(cancellationToken);
        var sizeGroups = sizes.GroupBy(size => new { size.SizeGroupId, size.GroupName })
            .Select(group => new CatalogSizeGroupDTO(group.Key.SizeGroupId, group.Key.GroupName,
                group.Select(size => size.Option).ToArray()))
            .ToArray();
        var now = DateTime.UtcNow;
        var discountsEndDate = await context.DiscountCampaignProducts.AsNoTracking()
            .Where(target => target.DiscountCampaign != null && target.DiscountCampaign.CancelledAt == null &&
                target.DiscountCampaign.StartDate <= now && target.DiscountCampaign.EndDate >= now &&
                context.ProductVariants.Any(variant => variant.AvailableQuantity > 0 &&
                    variant.Product != null && variant.Product.IsPublishedInCatalog &&
                    (target.ProductId == variant.ProductId || target.ProductPresentationId == variant.ProductPresentationId) &&
                    Math.Floor(Math.Max(0m,
                        target.DiscountTypeId == (int)DiscountTypeOption.FixedAmount ? variant.SalePrice - target.DiscountValue :
                        target.DiscountTypeId == (int)DiscountTypeOption.Percentage ? variant.SalePrice * (1 - target.DiscountValue / 100) :
                        target.DiscountTypeId == (int)DiscountTypeOption.FixedPrice ? target.DiscountValue : variant.SalePrice
                    ) * 100m + 0.5m) / 100m < variant.SalePrice))
            .MaxAsync(target => (DateTime?)target.DiscountCampaign!.EndDate, cancellationToken);
        return new(categories, sizes.Select(size => size.Option).ToArray(), sizeGroups, discountsEndDate);
    }

    internal static CatalogVariantDTO PriceVariant(Product product, ProductPresentation presentation,
        ProductVariant variant, DateTime now)
    {
        var discount = ProductService.GetBestActiveDiscount(product, presentation, variant, now);
        return new(variant.Id, variant.SizeId, variant.Size?.Name ?? "", presentation.Id, presentation.Name,
            Math.Max(0, variant.AvailableQuantity), variant.SalePrice, discount?.DiscountedSalePrice ?? variant.SalePrice);
    }

    private static IQueryable<Product> WithVariants(IQueryable<Product> products) => products
        .Include(product => product.ProductPresentations).ThenInclude(presentation => presentation.Color)
        .Include(product => product.DiscountCampaignProducts).ThenInclude(target => target.DiscountCampaign)
        .Include(product => product.ProductPresentations).ThenInclude(presentation => presentation.DiscountCampaignProducts)
            .ThenInclude(target => target.DiscountCampaign)
        .Include(product => product.ProductPresentations).ThenInclude(presentation => presentation.ProductVariants)
            .ThenInclude(variant => variant.Size)
        .AsSplitQuery();

    private static IQueryable<Product> WithImages(IQueryable<Product> products) => products
        .Include(product => product.ProductImages).ThenInclude(image => image.MediaAsset)
            .ThenInclude(asset => asset!.Variants).AsSplitQuery();

    private static IEnumerable<CatalogVariantDTO> ReadVariants(Product product, DateTime now) =>
        product.ProductPresentations.OrderBy(presentation => presentation.SortOrder).ThenBy(presentation => presentation.Id)
            .SelectMany(presentation => presentation.ProductVariants.OrderBy(variant => variant.Size?.DisplayOrder)
                .ThenBy(variant => variant.Id).Select(variant => PriceVariant(product, presentation, variant, now)));

    private static IQueryable<Product> FilterCategories(IQueryable<Product> candidates, CatalogQueryDTO request)
    {
        var categoryIds = FilterIds(request.CategoryIds, request.CategoryId);
        var subcategoryIds = FilterIds(request.SubcategoryIds, request.SubcategoryId);
        if (request.MatchAnyCategory && categoryIds.Length > 0 && subcategoryIds.Length > 0)
        {
            candidates = candidates.Where(product => subcategoryIds.Contains(product.SubcategoryId) ||
                (product.Subcategory != null && categoryIds.Contains(product.Subcategory.CategoryId)));
        }
        else
        {
            if (categoryIds.Length > 0)
                candidates = candidates.Where(product => product.Subcategory != null && categoryIds.Contains(product.Subcategory.CategoryId));
            if (subcategoryIds.Length > 0)
                candidates = candidates.Where(product => subcategoryIds.Contains(product.SubcategoryId));
        }
        return candidates;
    }

    private static int[] FilterIds(int[]? multiple, int? single) =>
        multiple is { Length: > 0 } ? multiple : single is int id ? [id] : [];

    private static CatalogVariantDTO[] MatchingVariants(Product product, int[] sizeIds, bool onSale, DateTime now) =>
        ReadVariants(product, now).Where(variant => variant.MaxQuantity > 0 &&
            (sizeIds.Length == 0 || sizeIds.Contains(variant.SizeId)) &&
            (!onSale || variant.FinalPrice < variant.OriginalPrice)).ToArray();

    private CatalogImageDTO[] ReadImages(Product product) => product.ProductImages
        .Where(image => image.MediaAsset is { Visibility: MediaVisibility.Public, Status: MediaAssetStatus.Ready })
        .OrderByDescending(image => image.IsPrimary).ThenBy(image => image.SortOrder).ThenBy(image => image.Id)
        .Select(image => (image.ProductPresentationId, Key: image.MediaAsset?.Variants
            .FirstOrDefault(variant => variant.Type == MediaVariantType.Web && variant.Bucket == MediaBucket.Public)?.StorageKey))
        .Where(image => image.Key is not null)
        .Select(image => new CatalogImageDTO(media.GetPublicUrl(image.Key!), image.ProductPresentationId)).ToArray();

    private static CatalogProductDTO Summarize(Product product, CatalogVariantDTO[] variants, CatalogImageDTO[] images)
    {
        var cheapest = variants.MinBy(variant => variant.FinalPrice)!;
        var presentations = product.ProductPresentations.ToDictionary(presentation => presentation.Id);
        var matchingSizeIds = variants.Select(variant => variant.SizeId).ToHashSet();
        var orderedSizes = product.ProductPresentations.SelectMany(presentation => presentation.ProductVariants)
            .Where(variant => matchingSizeIds.Contains(variant.SizeId))
            .Select(variant => variant.Size)
            .OfType<Size>()
            .DistinctBy(size => size.Id)
            .OrderBy(size => size.SizeGroupId).ThenBy(size => size.DisplayOrder)
            .ThenBy(size => size.Name).ThenBy(size => size.Id)
            .ToArray();
        var colors = variants.GroupBy(variant => variant.PresentationId)
            .Select(group =>
            {
                var color = presentations.GetValueOrDefault(group.Key)?.Color;
                var sizeIds = group.Select(variant => variant.SizeId).ToHashSet();
                return new CatalogColorDTO(group.Key, group.First().Presentation,
                    images.FirstOrDefault(image => image.PresentationId == group.Key)?.Url,
                    color?.HexCode, orderedSizes.Where(size => sizeIds.Contains(size.Id))
                        .Select(size => size.Name).Distinct().ToArray());
            })
            .ToArray();
        var cover = images.FirstOrDefault(image => colors.Any(color => color.Id == image.PresentationId))
            ?? images.FirstOrDefault(image => image.PresentationId is null);
        var sizes = orderedSizes.Select(size => size.Name).Distinct().ToArray();
        return new(product.Id, product.Code, product.Name, cover?.Url,
            sizes, cheapest.OriginalPrice, cheapest.FinalPrice,
            variants.Any(variant => variant.FinalPrice != cheapest.FinalPrice), colors);
    }
}
