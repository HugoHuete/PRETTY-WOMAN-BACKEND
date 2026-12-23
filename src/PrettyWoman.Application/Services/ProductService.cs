using Microsoft.EntityFrameworkCore;
using ClosedXML.Excel;
using PrettyWoman.Application.Common.Models;
using PrettyWoman.Application.DTOs.Products;
using PrettyWoman.Application.Exceptions;
using PrettyWoman.Application.Interfaces;
using PrettyWoman.Domain.Entities;
using PrettyWoman.Domain.Enums;

namespace PrettyWoman.Application.Services;

public class ProductService(IApplicationDbContext context, IMediaUrlResolver mediaUrlResolver) : IProductService
{
    private readonly IApplicationDbContext _context = context;

    public async Task UpdateCatalogPublicationAsync(int productId, bool isPublishedInCatalog, CancellationToken cancellationToken)
    {
        var product = await _context.Products.SingleOrDefaultAsync(item => item.Id == productId, cancellationToken)
            ?? throw new AppNotFoundException($"El producto con id '{productId}' no existe.");

        product.IsPublishedInCatalog = isPublishedInCatalog;
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProductInventorySnapshotDTO>> GetInventorySnapshotAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var products = await _context.Products.AsNoTracking()
            .OrderBy(product => product.Code)
            .Include(product => product.DiscountCampaignProducts)
                .ThenInclude(discount => discount.DiscountCampaign)
            .Include(product => product.ProductPresentations)
                .ThenInclude(presentation => presentation.DiscountCampaignProducts)
                    .ThenInclude(discount => discount.DiscountCampaign)
            .Include(product => product.ProductPresentations)
                .ThenInclude(presentation => presentation.ProductVariants.Where(variant => variant.AvailableQuantity > 0))
                    .ThenInclude(variant => variant.Size)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        return products.Select(product => new ProductInventorySnapshotDTO(
                product.Code,
                product.ProductPresentations
                    .OrderBy(presentation => presentation.SortOrder)
                    .ThenBy(presentation => presentation.Id)
                    .Select(presentation => new PresentationInventorySnapshotDTO(
                        presentation.Id,
                        presentation.Name,
                        presentation.ProductVariants
                            .OrderBy(variant => variant.Size != null ? variant.Size.DisplayOrder : 0)
                            .ThenBy(variant => variant.Id)
                            .Select(variant => new SizeInventorySnapshotDTO(
                                variant.Size?.Name,
                                variant.AvailableQuantity,
                                GetBestActiveDiscount(product, presentation, variant, now)?.DiscountedSalePrice
                                    ?? variant.SalePrice))
                            .ToList()))
                    .ToList()))
            .ToList();
    }

    public async Task<PaginatedResult<ProductDTO>> GetAllAsync(ProductQueryDTO query)
    {
        NormalizePagination(query);

        var productsQuery = _context.Products
            .AsNoTracking()
            .AsQueryable();

        productsQuery = ApplyProductFilters(productsQuery, query);

        var totalCount = await productsQuery.CountAsync();
        var orderedProducts = query.CodeDescending
            ? productsQuery.OrderByDescending(product => product.Code)
            : productsQuery.OrderBy(product => product.Code);
        var products = await orderedProducts
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(product => new ProductListProjection
            {
                Id = product.Id,
                SupplierProductCode = product.SupplierProductCode,
                Code = product.Code,
                Name = product.Name,
                SubcategoryId = product.SubcategoryId,
                IsPublishedInCatalog = product.IsPublishedInCatalog,
                SubcategoryName = product.Subcategory != null ? product.Subcategory.Name : null,
                CategoryId = product.Subcategory != null ? product.Subcategory.CategoryId : null,
                CategoryName = product.Subcategory != null && product.Subcategory.Category != null
                    ? product.Subcategory.Category.Name
                    : null,
                ProductImages = product.ProductImages
                    .Select(image => new ProductListImageProjection
                    {
                        ProductPresentationId = image.ProductPresentationId,
                        IsPrimary = image.IsPrimary,
                        SortOrder = image.SortOrder,
                        WebStorageKey = image.MediaAsset == null
                            ? null
                            : image.MediaAsset.Variants
                                .Where(variant => variant.Type == MediaVariantType.Web)
                                .Select(variant => variant.StorageKey)
                                .FirstOrDefault()
                    })
                    .ToList(),
                DiscountCampaigns = product.DiscountCampaignProducts
                    .Select(discount => new ProductListDiscountProjection
                    {
                        CampaignId = discount.DiscountCampaignId,
                        CampaignName = discount.DiscountCampaign!.Name,
                        StartDate = discount.DiscountCampaign.StartDate,
                        EndDate = discount.DiscountCampaign.EndDate,
                        CancelledAt = discount.DiscountCampaign.CancelledAt,
                        DiscountTypeId = discount.DiscountTypeId,
                        DiscountValue = discount.DiscountValue
                    })
                    .ToList(),
                Presentations = product.ProductPresentations
                    .Where(presentation => query.ColorIds.Count == 0 ||
                        (presentation.ColorId.HasValue && query.ColorIds.Contains(presentation.ColorId.Value)))
                    .Select(presentation => new ProductListPresentationProjection
                    {
                        Id = presentation.Id,
                        Name = presentation.Name,
                        ColorId = presentation.ColorId,
                        SortOrder = presentation.SortOrder,
                        DiscountCampaigns = presentation.DiscountCampaignProducts
                            .Select(discount => new ProductListDiscountProjection
                            {
                                CampaignId = discount.DiscountCampaignId,
                                CampaignName = discount.DiscountCampaign!.Name,
                                StartDate = discount.DiscountCampaign.StartDate,
                                EndDate = discount.DiscountCampaign.EndDate,
                                CancelledAt = discount.DiscountCampaign.CancelledAt,
                                DiscountTypeId = discount.DiscountTypeId,
                                DiscountValue = discount.DiscountValue
                            })
                            .ToList(),
                        ProductImages = presentation.ProductImages
                            .Select(image => new ProductListImageProjection
                            {
                                ProductPresentationId = image.ProductPresentationId,
                                IsPrimary = image.IsPrimary,
                                SortOrder = image.SortOrder,
                                WebStorageKey = image.MediaAsset == null
                                    ? null
                                    : image.MediaAsset.Variants
                                        .Where(variant => variant.Type == MediaVariantType.Web)
                                        .Select(variant => variant.StorageKey)
                                        .FirstOrDefault()
                            })
                            .ToList(),
                        ProductVariants = presentation.ProductVariants
                            .Select(productVariant => new ProductListVariantProjection
                            {
                                Id = productVariant.Id,
                                SizeId = productVariant.SizeId,
                                SizeName = productVariant.Size != null ? productVariant.Size.Name : null,
                                DisplayOrder = productVariant.Size != null ? productVariant.Size.DisplayOrder : 0,
                                Quantity = productVariant.Quantity,
                                ReceivedQuantity = productVariant.ReceivedQuantity,
                                AvailableQuantity = productVariant.AvailableQuantity,
                                ReservedQuantity = productVariant.ReservedQuantity,
                                UnavailableQuantity = productVariant.UnavailableQuantity,
                                SalePrice = productVariant.SalePrice,
                                UnitCostNio = productVariant.UnitCostNio,
                            })
                            .ToList()
                    })
                    .ToList()
            })
            .ToListAsync();

        var now = DateTime.UtcNow;
        var items = products
            .Select(product => MapProjectedProduct(product, query, now))
            .ToList();

        return new PaginatedResult<ProductDTO>
        {
            Items = items,
            Page = query.Page,
            PageSize = query.PageSize,
            TotalCount = totalCount
        };
    }

    public async Task<byte[]> ExportAsync(ProductQueryDTO query)
    {
        var products = await ApplyProductFilters(_context.Products.AsNoTracking(), query)
            .Include(product => product.DiscountCampaignProducts)
                .ThenInclude(discount => discount.DiscountCampaign)
            .Include(product => product.ProductVariants)
                .ThenInclude(productVariant => productVariant.Size)
            .Include(product => product.ProductPresentations)
                .ThenInclude(presentation => presentation.ProductImages)
                    .ThenInclude(image => image.MediaAsset)
                        .ThenInclude(asset => asset!.Variants)
            .Include(product => product.ProductPresentations)
                .ThenInclude(presentation => presentation.ProductVariants)
                    .ThenInclude(productVariant => productVariant.Size)
            .Include(product => product.ProductPresentations)
                .ThenInclude(presentation => presentation.DiscountCampaignProducts)
                    .ThenInclude(discount => discount.DiscountCampaign)
            .OrderBy(product => product.Name)
            .ThenBy(product => product.Code)
            .ToListAsync();

        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Productos");
        var headers = new[]
        {
            "Producto",
            "Código",
            "Código proveedor",
            "Talla",
            "Variante",
            "Cantidad",
            "Recibida",
            "Disponible",
            "Reservada",
            "No disponible",
            "Costo unitario",
            "Precio de venta",
            "Precio con descuento",
            "Campaña de descuento"
        };

        for (var column = 0; column < headers.Length; column++)
        {
            worksheet.Cell(1, column + 1).Value = headers[column];
        }

        var headerRange = worksheet.Range(1, 1, 1, headers.Length);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Fill.BackgroundColor = XLColor.LightGray;

        var row = 2;
        var now = DateTime.UtcNow;
        foreach (var product in products)
        {
            foreach (var productVariant in product.ProductPresentations
                .Where(presentation => query.ColorIds.Count == 0 ||
                    (presentation.ColorId.HasValue && query.ColorIds.Contains(presentation.ColorId.Value)))
                .SelectMany(presentation => presentation.ProductVariants)
                .Where(productVariant => MatchesVariantFilters(productVariant, query))
                .OrderBy(productVariant => productVariant.Size?.DisplayOrder ?? 0)
                .ThenBy(productVariant => product.ProductPresentations
                    .Where(presentation => presentation.ProductVariants.Any(variant => variant.Id == productVariant.Id))
                    .Select(presentation => presentation.Name)
                    .FirstOrDefault()))
            {
                var presentation = product.ProductPresentations.Single(presentation => presentation.ProductVariants.Any(variant => variant.Id == productVariant.Id));
                var discount = GetBestActiveDiscount(product, presentation, productVariant, now);
                worksheet.Cell(row, 1).Value = product.Name;
                worksheet.Cell(row, 2).Value = product.Code;
                worksheet.Cell(row, 3).Value = product.SupplierProductCode;
                worksheet.Cell(row, 4).Value = productVariant.Size?.Name ?? string.Empty;
                worksheet.Cell(row, 5).Value = product.ProductPresentations
                    .Where(presentation => presentation.ProductVariants.Any(variant => variant.Id == productVariant.Id))
                    .Select(presentation => presentation.Name)
                    .FirstOrDefault() ?? string.Empty;
                worksheet.Cell(row, 6).Value = productVariant.Quantity;
                worksheet.Cell(row, 7).Value = productVariant.ReceivedQuantity;
                worksheet.Cell(row, 8).Value = productVariant.AvailableQuantity;
                worksheet.Cell(row, 9).Value = productVariant.ReservedQuantity;
                worksheet.Cell(row, 10).Value = productVariant.UnavailableQuantity;
                worksheet.Cell(row, 11).Value = productVariant.UnitCostNio;
                worksheet.Cell(row, 12).Value = productVariant.SalePrice;
                worksheet.Cell(row, 13).Value = discount?.DiscountedSalePrice;
                worksheet.Cell(row, 14).Value = discount?.CampaignName ?? string.Empty;
                row++;
            }
        }

        worksheet.Columns().AdjustToContents();
        worksheet.SheetView.FreezeRows(1);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public async Task<ProductDTO> GetByIdAsync(int id)
    {
        var product = await _context.Products
            .AsNoTracking()
            .Include(product => product.Subcategory)
                .ThenInclude(subcategory => subcategory!.Category)
            .Include(product => product.ProductImages)
                .ThenInclude(productImage => productImage.MediaAsset)
                    .ThenInclude(mediaAsset => mediaAsset!.Variants)
            .Include(product => product.DiscountCampaignProducts)
                .ThenInclude(discount => discount.DiscountCampaign)
            .Include(product => product.ProductPresentations)
                .ThenInclude(presentation => presentation.ProductImages)
                    .ThenInclude(image => image.MediaAsset)
                        .ThenInclude(asset => asset!.Variants)
            .Include(product => product.ProductPresentations)
                .ThenInclude(presentation => presentation.ProductVariants)
                    .ThenInclude(productVariant => productVariant.Size)
            .Include(product => product.ProductPresentations)
                .ThenInclude(presentation => presentation.DiscountCampaignProducts)
                    .ThenInclude(discount => discount.DiscountCampaign)
            .FirstOrDefaultAsync(product => product.Id == id)
            ?? throw new AppNotFoundException($"El producto con id '{id}' no existe.");

        return MapProduct(product, new ProductQueryDTO(), DateTime.UtcNow);
    }

    public async Task UpdatePriceAsync(int productId, int productVariantId, UpdateProductPriceDTO request)
    {
        var productVariant = await _context.ProductVariants
            .FirstOrDefaultAsync(productVariant => productVariant.Id == productVariantId && productVariant.ProductId == productId)
            ?? throw new AppNotFoundException($"La variante con id '{productVariantId}' no existe para el producto con id '{productId}'.");

        productVariant.SalePrice = request.SalePrice;
        await _context.SaveChangesAsync();
    }

    public async Task UpdatePriceForProductAsync(int productId, UpdateProductPriceDTO request)
    {
        var productExists = await _context.Products
            .AsNoTracking()
            .AnyAsync(product => product.Id == productId);

        if (!productExists)
        {
            throw new AppNotFoundException($"El producto con id '{productId}' no existe.");
        }

        var productVariants = await _context.ProductVariants
            .Where(productVariant => productVariant.ProductId == productId)
            .ToListAsync();

        foreach (var productVariant in productVariants)
        {
            productVariant.SalePrice = request.SalePrice;
        }

        await _context.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<ProductColorDTO>> GetColorsAsync(CancellationToken cancellationToken) =>
        await _context.Colors.AsNoTracking().OrderBy(color => color.Name)
            .Select(color => new ProductColorDTO(color.Id, color.Name, color.HexCode))
            .ToListAsync(cancellationToken);

    public Task<ProductColorDTO> CreateColorAsync(SaveProductColorDTO request, CancellationToken cancellationToken) =>
        SaveColorAsync(null, request, cancellationToken);

    public Task<ProductColorDTO> UpdateColorAsync(int colorId, SaveProductColorDTO request,
        CancellationToken cancellationToken) => SaveColorAsync(colorId, request, cancellationToken);

    private async Task<ProductColorDTO> SaveColorAsync(int? colorId, SaveProductColorDTO request,
        CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim();
        var hexCode = request.HexCode?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(name) || name.Length > 50)
        {
            throw new AppBadRequestException("El nombre debe tener entre 1 y 50 caracteres.");
        }

        if (hexCode is not { Length: 7 } || hexCode[0] != '#' || !hexCode.Skip(1).All(Uri.IsHexDigit))
        {
            throw new AppBadRequestException("El hexadecimal debe tener el formato #RRGGBB.");
        }

        var color = colorId is int id
            ? await _context.Colors.SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
                ?? throw new AppNotFoundException($"El color con id '{id}' no existe.")
            : new Color { Name = name, HexCode = hexCode };

        if (await _context.Colors.AnyAsync(item => (colorId == null || item.Id != colorId) && item.Name == name,
                cancellationToken))
        {
            throw new AppBadRequestException("Ya existe un color con ese nombre.");
        }

        color.Name = name;
        color.HexCode = hexCode;
        if (colorId is null)
        {
            _context.Colors.Add(color);
        }

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is { } cause &&
            cause.GetType().Name == "PostgresException" &&
            cause.Message.Contains("ix_colors_name", StringComparison.Ordinal))
        {
            throw new AppBadRequestException("Ya existe un color con ese nombre.");
        }

        return new ProductColorDTO(color.Id, color.Name, color.HexCode);
    }

    public async Task UpdatePresentationColorAsync(int productId, int presentationId, int? colorId,
        CancellationToken cancellationToken)
    {
        var presentation = await _context.ProductPresentations.SingleOrDefaultAsync(item =>
            item.Id == presentationId && item.ProductId == productId, cancellationToken)
            ?? throw new AppNotFoundException($"La presentación con id '{presentationId}' no existe para el producto con id '{productId}'.");
        if (colorId is int id && !await _context.Colors.AnyAsync(color => color.Id == id, cancellationToken))
            throw new AppNotFoundException($"El color con id '{id}' no existe.");

        presentation.ColorId = colorId;
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdatePriceForPresentationAsync(int productId, int productPresentationId, UpdateProductPriceDTO request)
    {
        var presentationExists = await _context.ProductPresentations
            .AsNoTracking()
            .AnyAsync(presentation => presentation.Id == productPresentationId && presentation.ProductId == productId);

        if (!presentationExists)
        {
            throw new AppNotFoundException($"La presentacion con id '{productPresentationId}' no existe para el producto con id '{productId}'.");
        }

        var productVariants = await _context.ProductVariants
            .Where(productVariant => productVariant.ProductId == productId &&
                productVariant.ProductPresentationId == productPresentationId)
            .ToListAsync();

        foreach (var productVariant in productVariants)
        {
            productVariant.SalePrice = request.SalePrice;
        }

        await _context.SaveChangesAsync();
    }

    public async Task<ProductInventoryHistoryDTO> GetInventoryHistoryAsync(int productId, CancellationToken cancellationToken)
    {
        var movements = await GetInventoryMovementsAsync(productId);
        var presentations = await _context.ProductPresentations
            .AsNoTracking()
            .Where(presentation => presentation.ProductId == productId)
            .OrderBy(presentation => presentation.SortOrder)
            .ThenBy(presentation => presentation.Name)
            .ThenBy(presentation => presentation.Id)
            .Select(presentation => new InventoryHistoryPresentationDTO(
                presentation.Id,
                presentation.Name,
                presentation.ProductVariants
                    .OrderBy(variant => variant.Size == null ? 0 : variant.Size.DisplayOrder)
                    .ThenBy(variant => variant.Id)
                    .Select(variant => new InventoryHistorySizeDTO(
                        variant.Id, variant.SizeId, variant.Size == null ? null : variant.Size.Name))
                    .ToList()))
            .ToListAsync(cancellationToken);

        return new ProductInventoryHistoryDTO(movements, presentations);
    }

    public async Task<IEnumerable<ProductInventoryMovementDTO>> GetInventoryMovementsAsync(int productId, int? productVariantId = null)
    {
        var productExists = await _context.Products
            .AsNoTracking()
            .AnyAsync(product => product.Id == productId);

        if (!productExists)
        {
            throw new AppNotFoundException($"El producto con id '{productId}' no existe.");
        }

        if (productVariantId.HasValue)
        {
            var productBelongsToProduct = await _context.ProductVariants
                .AsNoTracking()
                .AnyAsync(productVariant => productVariant.Id == productVariantId.Value && productVariant.ProductId == productId);

            if (!productBelongsToProduct)
            {
                throw new AppNotFoundException($"La variante con id '{productVariantId.Value}' no existe para el producto con id '{productId}'.");
            }
        }

        var movementsQuery = _context.InventoryMovements
            .AsNoTracking()
            .Where(movement => movement.ProductVariant != null && movement.ProductVariant.ProductId == productId);

        if (productVariantId.HasValue)
        {
            movementsQuery = movementsQuery.Where(movement => movement.ProductId == productVariantId.Value);
        }

        var movements = await movementsQuery
            .OrderByDescending(movement => movement.MovementDate)
            .ThenByDescending(movement => movement.CreatedAt)
            .ThenByDescending(movement => movement.Id)
            .Select(movement => new ProductInventoryMovementDTO
            {
                Id = movement.Id,
                ProductVariantId = movement.ProductId,
                ProductId = movement.ProductVariant!.ProductId,
                ProductName = movement.ProductVariant.Product != null ? movement.ProductVariant.Product.Name : null,
                ProductCode = movement.ProductVariant.Product != null ? movement.ProductVariant.Product.Code : null,
                SizeId = movement.ProductVariant.SizeId,
                SizeName = movement.ProductVariant.Size != null ? movement.ProductVariant.Size.Name : null,
                Variant = movement.ProductVariant.ProductPresentation != null ? movement.ProductVariant.ProductPresentation.Name : null,
                MovementDate = movement.MovementDate,
                InventoryMovementTypeId = movement.InventoryMovementTypeId,
                InventoryMovementTypeName = movement.InventoryMovementType != null ? movement.InventoryMovementType.Name : null,
                FromStockBucketId = movement.FromStockBucketId,
                FromStockBucketName = movement.FromStockBucket != null ? movement.FromStockBucket.Name : null,
                ToStockBucketId = movement.ToStockBucketId,
                ToStockBucketName = movement.ToStockBucket != null ? movement.ToStockBucket.Name : null,
                Quantity = movement.Quantity,
                AvailableQuantityAfter = movement.ProductVariant.AvailableQuantity,
                OrderId = movement.OrderId,
                SaleProductId = movement.SaleProductId,
                SaleId = (movement.ExchangeReturnItem != null && movement.ExchangeReturnItem.SaleExchange != null
                        ? (int?)movement.ExchangeReturnItem.SaleExchange.OriginalSaleId : null)
                    ?? (movement.ExchangeOutboundItem != null && movement.ExchangeOutboundItem.SaleExchange != null
                        ? (int?)movement.ExchangeOutboundItem.SaleExchange.OriginalSaleId : null)
                    ?? (movement.SaleReturnItem != null && movement.SaleReturnItem.SaleReturn != null
                        ? (int?)movement.SaleReturnItem.SaleReturn.OriginalSaleId : null)
                    ?? (movement.SaleProduct != null ? (int?)movement.SaleProduct.SaleId : null)
                    ?? (movement.ProductHold != null ? movement.ProductHold.SaleId : null),
                SaleExchangeId = movement.ExchangeReturnItem != null ? movement.ExchangeReturnItem.SaleExchangeId
                    : movement.ExchangeOutboundItem != null ? movement.ExchangeOutboundItem.SaleExchangeId : null,
                SaleReturnId = movement.SaleReturnItem != null ? movement.SaleReturnItem.SaleReturnId : null,
                InventoryAdjustmentId = movement.InventoryAdjustmentItem != null
                    ? movement.InventoryAdjustmentItem.InventoryAdjustmentId : null,
                ProductHoldId = movement.ProductHoldId,
                ProductInventoryIssueId = movement.ProductInventoryIssueId,
                Comments = movement.Comments,
                CreatedAt = movement.CreatedAt
            })
            .ToListAsync();

        // Walk backwards from the current stock, undoing each movement after recording its balance.
        const int availableBucket = (int)InventoryStockBucketOption.Available;
        var availableByVariant = new Dictionary<int, int>();
        foreach (var movement in movements)
        {
            var available = availableByVariant.GetValueOrDefault(movement.ProductVariantId, movement.AvailableQuantityAfter);
            movement.AvailableQuantityAfter = available;
            availableByVariant[movement.ProductVariantId] = available
                + (movement.FromStockBucketId == availableBucket ? movement.Quantity : 0)
                - (movement.ToStockBucketId == availableBucket ? movement.Quantity : 0);
        }

        return movements;
    }

    private static IQueryable<Product> ApplyProductFilters(IQueryable<Product> query, ProductQueryDTO filters)
    {
        if (filters.ProductIds.Count > 0)
        {
            query = query.Where(product => filters.ProductIds.Contains(product.Id));
        }

        if (filters.Code.Count > 0)
        {
            query = query.Where(product => filters.Code.Contains(product.Code));
        }

        if (filters.DiscountCampaignId.HasValue)
        {
            query = query.Where(product => product.DiscountCampaignProducts
                .Any(discount => discount.DiscountCampaignId == filters.DiscountCampaignId.Value) ||
                product.ProductPresentations.Any(presentation => presentation.DiscountCampaignProducts
                    .Any(discount => discount.DiscountCampaignId == filters.DiscountCampaignId.Value)));
        }

        if (filters.IsPublishedInCatalog is bool published)
        {
            query = query.Where(product => product.IsPublishedInCatalog == published);
        }

        if (filters.CategoryId.HasValue)
        {
            query = query.Where(product =>
                product.Subcategory != null &&
                product.Subcategory.CategoryId == filters.CategoryId.Value);
        }

        if (filters.SubcategoryId.HasValue)
        {
            query = query.Where(product => product.SubcategoryId == filters.SubcategoryId.Value);
        }

        if (filters.ProductVariantIds.Count > 0 || filters.SizeId.HasValue || filters.Availability.HasValue ||
            filters.ColorIds.Count > 0)
        {
            query = query.Where(product => product.ProductVariants.Any(productVariant =>
                (filters.ProductVariantIds.Count == 0 || filters.ProductVariantIds.Contains(productVariant.Id)) &&
                (filters.ColorIds.Count == 0 ||
                    (productVariant.ProductPresentation != null &&
                        productVariant.ProductPresentation.ColorId.HasValue &&
                        filters.ColorIds.Contains(productVariant.ProductPresentation.ColorId.Value))) &&
                (!filters.SizeId.HasValue || productVariant.SizeId == filters.SizeId.Value) &&
                (!filters.Availability.HasValue ||
                    (filters.Availability.Value == ProductAvailabilityFilter.Available && productVariant.AvailableQuantity > 0) ||
                    (filters.Availability.Value == ProductAvailabilityFilter.Reserved && productVariant.ReservedQuantity > 0) ||
                    (filters.Availability.Value == ProductAvailabilityFilter.Unavailable && productVariant.UnavailableQuantity > 0))));
        }

        return query;
    }

    private ProductDTO MapProduct(Product product, ProductQueryDTO query, DateTime now)
    {
        return new ProductDTO
        {
            Id = product.Id,
            SupplierProductCode = product.SupplierProductCode,
            Code = product.Code,
            Name = product.Name,
            IsPublishedInCatalog = product.IsPublishedInCatalog,
            SubcategoryId = product.SubcategoryId,
            SubcategoryName = product.Subcategory?.Name,
            CategoryId = product.Subcategory?.CategoryId,
            CategoryName = product.Subcategory?.Category?.Name,
            PrimaryImageUrl = GetProductPrimaryImageUrl(product),
            Presentations = product.ProductPresentations
                .OrderBy(presentation => presentation.SortOrder)
                .ThenBy(presentation => presentation.Name)
                .Select(presentation => new ProductPresentationDTO
                {
                    Id = presentation.Id,
                    Name = presentation.Name,
                    ColorId = presentation.ColorId,
                    SortOrder = presentation.SortOrder,
                    PrimaryImageUrl = GetPresentationPrimaryImageUrl(product, presentation),
                    Sizes = presentation.ProductVariants
                        .Where(productVariant => MatchesVariantFilters(productVariant, query))
                        .OrderBy(productVariant => productVariant.Size?.DisplayOrder ?? 0)
                        .Select(productVariant => MapProductVariant(product, presentation, productVariant, now))
                        .ToList()
                })
                .Where(presentation => presentation.Sizes.Count > 0)
                .ToList()
        };
    }

    private ProductDTO MapProjectedProduct(ProductListProjection product, ProductQueryDTO query, DateTime now)
    {
        return new ProductDTO
        {
            Id = product.Id,
            SupplierProductCode = product.SupplierProductCode,
            Code = product.Code,
            Name = product.Name,
            IsPublishedInCatalog = product.IsPublishedInCatalog,
            SubcategoryId = product.SubcategoryId,
            SubcategoryName = product.SubcategoryName,
            CategoryId = product.CategoryId,
            CategoryName = product.CategoryName,
            PrimaryImageUrl = GetProductPrimaryImageUrl(product),
            Presentations = product.Presentations
                .OrderBy(presentation => presentation.SortOrder)
                .ThenBy(presentation => presentation.Name)
                .Select(presentation =>
                {
                    var sizes = presentation.ProductVariants
                        .Where(productVariant => MatchesVariantFilters(productVariant, query))
                        .OrderBy(productVariant => productVariant.DisplayOrder)
                        .Select(productVariant => MapProductVariant(product, presentation, productVariant, now))
                        .ToList();

                    return new ProductPresentationDTO
                    {
                        Id = presentation.Id,
                        Name = presentation.Name,
                        ColorId = presentation.ColorId,
                        SortOrder = presentation.SortOrder,
                        PrimaryImageUrl = GetPresentationPrimaryImageUrl(product, presentation),
                        Sizes = sizes
                    };
                })
                .Where(presentation => presentation.Sizes.Count > 0)
                .ToList()
        };
    }

    private string? GetProductPrimaryImageUrl(ProductListProjection product)
    {
        var primaryImage = product.ProductImages
            .Where(image => image.IsPrimary && image.ProductPresentationId is null)
            .OrderBy(image => image.SortOrder)
            .FirstOrDefault();

        primaryImage ??= product.Presentations
            .OrderBy(presentation => presentation.SortOrder)
            .SelectMany(presentation => presentation.ProductImages.Where(image => image.IsPrimary).OrderBy(image => image.SortOrder))
            .FirstOrDefault();

        return GetImageUrl(primaryImage?.WebStorageKey);
    }

    private string? GetPresentationPrimaryImageUrl(
        ProductListProjection product,
        ProductListPresentationProjection presentation)
    {
        var primaryImage = presentation.ProductImages
            .Where(image => image.IsPrimary)
            .OrderBy(image => image.SortOrder)
            .FirstOrDefault();

        primaryImage ??= product.ProductImages
            .Where(image => image.IsPrimary && image.ProductPresentationId is null)
            .OrderBy(image => image.SortOrder)
            .FirstOrDefault();

        return GetImageUrl(primaryImage?.WebStorageKey);
    }

    private ProductVariantDTO MapProductVariant(
        ProductListProjection product,
        ProductListPresentationProjection presentation,
        ProductListVariantProjection productVariant,
        DateTime now)
    {
        var discount = GetBestActiveDiscount(product, presentation, productVariant, now);

        return new ProductVariantDTO
        {
            Id = productVariant.Id,
            SizeId = productVariant.SizeId,
            SizeName = productVariant.SizeName,
            Quantity = productVariant.Quantity,
            ReceivedQuantity = productVariant.ReceivedQuantity,
            AvailableQuantity = productVariant.AvailableQuantity,
            ReservedQuantity = productVariant.ReservedQuantity,
            UnavailableQuantity = productVariant.UnavailableQuantity,
            SalePrice = productVariant.SalePrice,
            UnitCostNio = productVariant.UnitCostNio,
            DiscountedSalePrice = discount?.DiscountedSalePrice,
            DiscountCampaignId = discount?.CampaignId,
            DiscountCampaignName = discount?.CampaignName
        };
    }

    private static bool MatchesVariantFilters(ProductListVariantProjection productVariant, ProductQueryDTO query) =>
        (query.ProductVariantIds.Count == 0 || query.ProductVariantIds.Contains(productVariant.Id)) &&
        (!query.SizeId.HasValue || productVariant.SizeId == query.SizeId.Value) &&
        (!query.Availability.HasValue ||
            (query.Availability.Value == ProductAvailabilityFilter.Available && productVariant.AvailableQuantity > 0) ||
            (query.Availability.Value == ProductAvailabilityFilter.Reserved && productVariant.ReservedQuantity > 0) ||
            (query.Availability.Value == ProductAvailabilityFilter.Unavailable && productVariant.UnavailableQuantity > 0));

    private static ActiveDiscountDTO? GetBestActiveDiscount(
        ProductListProjection product,
        ProductListPresentationProjection presentation,
        ProductListVariantProjection productVariant,
        DateTime now)
    {
        var presentationDiscounts = presentation.DiscountCampaigns
            .Where(discount =>
                discount.CancelledAt is null &&
                discount.StartDate <= now &&
                discount.EndDate >= now)
            .Select(discount => new ActiveDiscountDTO(
                discount.CampaignId,
                discount.CampaignName,
                CalculateDiscountedPrice(productVariant.SalePrice, discount.DiscountTypeId, discount.DiscountValue)))
            .Where(discount => discount.DiscountedSalePrice < productVariant.SalePrice)
            .ToList();

        var candidateDiscounts = presentationDiscounts.Count > 0
            ? presentationDiscounts
            : product.DiscountCampaigns
                .Where(discount =>
                    discount.CancelledAt is null &&
                    discount.StartDate <= now &&
                    discount.EndDate >= now)
                .Select(discount => new ActiveDiscountDTO(
                    discount.CampaignId,
                    discount.CampaignName,
                    CalculateDiscountedPrice(productVariant.SalePrice, discount.DiscountTypeId, discount.DiscountValue)))
                .Where(discount => discount.DiscountedSalePrice < productVariant.SalePrice)
                .ToList();

        return candidateDiscounts
            .OrderBy(discount => discount.DiscountedSalePrice)
            .ThenBy(discount => discount.CampaignId)
            .FirstOrDefault();
    }
    private string? GetImageUrl(string? storageKey)
    {
        return storageKey is null ? null : mediaUrlResolver.GetPublicUrl(storageKey);
    }

    private string? GetProductPrimaryImageUrl(Product product)
    {
        var primaryImage = product.ProductImages
            .Where(image => image.IsPrimary && image.ProductPresentationId is null)
            .OrderBy(image => image.SortOrder)
            .FirstOrDefault();

        primaryImage ??= product.ProductPresentations
            .OrderBy(presentation => presentation.SortOrder)
            .SelectMany(presentation => presentation.ProductImages.Where(image => image.IsPrimary).OrderBy(image => image.SortOrder))
            .FirstOrDefault();

        return GetImageUrl(primaryImage);
    }

    private string? GetPresentationPrimaryImageUrl(Product product, ProductPresentation presentation)
    {
        var primaryImage = presentation.ProductImages
            .Where(image => image.IsPrimary)
            .OrderBy(image => image.SortOrder)
            .FirstOrDefault();

        primaryImage ??= product.ProductImages
            .Where(image => image.IsPrimary && image.ProductPresentationId is null)
            .OrderBy(image => image.SortOrder)
            .FirstOrDefault();

        return GetImageUrl(primaryImage);
    }

    private string? GetImageUrl(ProductImage? primaryImage)
    {

        var storageKey = primaryImage?.MediaAsset?.Variants
            .FirstOrDefault(variant => variant.Type == MediaVariantType.Web)
            ?.StorageKey;

        return storageKey is null ? null : mediaUrlResolver.GetPublicUrl(storageKey);
    }

    private static bool MatchesVariantFilters(ProductVariant productVariant, ProductQueryDTO query) =>
        (query.ProductVariantIds.Count == 0 || query.ProductVariantIds.Contains(productVariant.Id)) &&
        (!query.SizeId.HasValue || productVariant.SizeId == query.SizeId.Value) &&
        (!query.Availability.HasValue ||
            (query.Availability.Value == ProductAvailabilityFilter.Available && productVariant.AvailableQuantity > 0) ||
            (query.Availability.Value == ProductAvailabilityFilter.Reserved && productVariant.ReservedQuantity > 0) ||
            (query.Availability.Value == ProductAvailabilityFilter.Unavailable && productVariant.UnavailableQuantity > 0));

    private static ProductVariantDTO MapProductVariant(
        Product product,
        ProductPresentation presentation,
        ProductVariant productVariant,
        DateTime now)
    {
        var discount = GetBestActiveDiscount(product, presentation, productVariant, now);

        return new ProductVariantDTO
        {
            Id = productVariant.Id,
            SizeId = productVariant.SizeId,
            SizeName = productVariant.Size?.Name,
            Quantity = productVariant.Quantity,
            ReceivedQuantity = productVariant.ReceivedQuantity,
            AvailableQuantity = productVariant.AvailableQuantity,
            ReservedQuantity = productVariant.ReservedQuantity,
            UnavailableQuantity = productVariant.UnavailableQuantity,
            SalePrice = productVariant.SalePrice,
            UnitCostNio = productVariant.UnitCostNio,
            DiscountedSalePrice = discount?.DiscountedSalePrice,
            DiscountCampaignId = discount?.CampaignId,
            DiscountCampaignName = discount?.CampaignName
        };
    }

    internal static ActiveDiscountDTO? GetBestActiveDiscount(
        Product product,
        ProductPresentation presentation,
        ProductVariant productVariant,
        DateTime now)
    {
        return GetBestActiveDiscount(product.DiscountCampaignProducts, presentation.DiscountCampaignProducts,
            productVariant.SalePrice, now);
    }

    internal static ActiveDiscountDTO? GetBestActiveDiscount(
        IEnumerable<DiscountCampaignProduct> productTargets,
        IEnumerable<DiscountCampaignProduct> presentationTargets,
        decimal salePrice,
        DateTime now)
    {
        IEnumerable<ActiveDiscountDTO> Eligible(IEnumerable<DiscountCampaignProduct> targets) => targets
            .Where(discount =>
                discount.DiscountCampaign is { CancelledAt: null } campaign &&
                campaign.StartDate <= now &&
                campaign.EndDate >= now)
            .Select(discount => new ActiveDiscountDTO(
                discount.DiscountCampaignId,
                discount.DiscountCampaign!.Name,
                CalculateDiscountedPrice(salePrice, discount.DiscountTypeId, discount.DiscountValue)))
            .Where(discount => discount.DiscountedSalePrice < salePrice);

        var presentationDiscounts = Eligible(presentationTargets).ToList();
        var candidateDiscounts = presentationDiscounts.Count > 0 ? presentationDiscounts : Eligible(productTargets);

        return candidateDiscounts
            .OrderBy(discount => discount.DiscountedSalePrice)
            .ThenBy(discount => discount.CampaignId)
            .FirstOrDefault();
    }

    private static decimal CalculateDiscountedPrice(decimal salePrice, int discountTypeId, decimal discountValue)
    {
        var discountedPrice = (DiscountTypeOption)discountTypeId switch
        {
            DiscountTypeOption.FixedAmount => salePrice - discountValue,
            DiscountTypeOption.Percentage => salePrice * (1 - discountValue / 100),
            DiscountTypeOption.FixedPrice => discountValue,
            _ => salePrice
        };

        return Math.Round(Math.Max(0, discountedPrice), 2, MidpointRounding.AwayFromZero);
    }

    private static void NormalizePagination(ProductQueryDTO query)
    {
        if (query.Page <= 0)
        {
            query.Page = 1;
        }

        if (query.PageSize <= 0)
        {
            query.PageSize = 20;
        }

        if (query.PageSize > 200)
        {
            query.PageSize = 200;
        }
    }

    private sealed class ProductListProjection
    {
        public bool IsPublishedInCatalog { get; init; }
        public int Id { get; init; }
        public required string SupplierProductCode { get; init; }
        public int Code { get; init; }
        public required string Name { get; init; }
        public int SubcategoryId { get; init; }
        public string? SubcategoryName { get; init; }
        public int? CategoryId { get; init; }
        public string? CategoryName { get; init; }
        public List<ProductListImageProjection> ProductImages { get; init; } = [];
        public List<ProductListDiscountProjection> DiscountCampaigns { get; init; } = [];
        public List<ProductListPresentationProjection> Presentations { get; init; } = [];
    }

    private sealed class ProductListPresentationProjection
    {
        public int Id { get; init; }
        public string? Name { get; init; }
        public int? ColorId { get; init; }
        public int SortOrder { get; init; }
        public List<ProductListImageProjection> ProductImages { get; init; } = [];
        public List<ProductListDiscountProjection> DiscountCampaigns { get; init; } = [];
        public List<ProductListVariantProjection> ProductVariants { get; init; } = [];
    }

    private sealed class ProductListVariantProjection
    {
        public int Id { get; init; }
        public int SizeId { get; init; }
        public string? SizeName { get; init; }
        public int DisplayOrder { get; init; }
        public int Quantity { get; init; }
        public int ReceivedQuantity { get; init; }
        public int AvailableQuantity { get; init; }
        public int ReservedQuantity { get; init; }
        public int UnavailableQuantity { get; init; }
        public decimal SalePrice { get; init; }
        public decimal UnitCostNio { get; init; }
    }

    private sealed class ProductListImageProjection
    {
        public int? ProductPresentationId { get; init; }
        public bool IsPrimary { get; init; }
        public int SortOrder { get; init; }
        public string? WebStorageKey { get; init; }
    }

    private sealed class ProductListDiscountProjection
    {
        public int CampaignId { get; init; }
        public required string CampaignName { get; init; }
        public DateTime StartDate { get; init; }
        public DateTime EndDate { get; init; }
        public DateTime? CancelledAt { get; init; }
        public int DiscountTypeId { get; init; }
        public decimal DiscountValue { get; init; }
    }

    internal sealed record ActiveDiscountDTO(int CampaignId, string CampaignName, decimal DiscountedSalePrice);
}
