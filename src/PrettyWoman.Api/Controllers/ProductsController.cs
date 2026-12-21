using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PrettyWoman.Application.Common.Models;
using PrettyWoman.Application.Common.Security;
using PrettyWoman.Application.DTOs.Products;
using PrettyWoman.Application.Interfaces;

namespace PrettyWoman.Api.Controllers;

[ApiController]
[Route("api/v1/products")]
[Authorize(Policy = AppPolicies.RequireEmployeeRole)]
public class ProductsController(IProductService productService, IProductImageService productImageService) : ControllerBase
{
    private readonly IProductService _productService = productService;
    private readonly IProductImageService _productImageService = productImageService;

    [HttpPatch("{productId:int}/catalog-publication")]
    [Authorize(Policy = AppPolicies.RequireAdminRole)]
    public async Task<IActionResult> UpdateCatalogPublication(int productId, UpdateCatalogPublicationDTO request,
        CancellationToken cancellationToken)
    {
        await _productService.UpdateCatalogPublicationAsync(productId, request.IsPublishedInCatalog, cancellationToken);
        return NoContent();
    }

    [HttpGet]
    public async Task<ActionResult<PaginatedResult<ProductDTO>>> GetAll([FromQuery] ProductQueryDTO query)
    {
        var productVariants = await _productService.GetAllAsync(query);
        return Ok(productVariants);
    }

    [HttpGet("inventory-snapshot")]
    public async Task<ActionResult<IReadOnlyList<ProductInventorySnapshotDTO>>> GetInventorySnapshot(CancellationToken cancellationToken) =>
        Ok(await _productService.GetInventorySnapshotAsync(cancellationToken));

    [HttpGet("colors")]
    public async Task<ActionResult<IReadOnlyList<ProductColorDTO>>> GetColors(CancellationToken cancellationToken) =>
        Ok(await _productService.GetColorsAsync(cancellationToken));

    [HttpPost("colors")]
    [Authorize(Policy = AppPolicies.RequireAdminRole)]
    public async Task<ActionResult<ProductColorDTO>> CreateColor(SaveProductColorDTO request,
        CancellationToken cancellationToken) =>
        StatusCode(StatusCodes.Status201Created, await _productService.CreateColorAsync(request, cancellationToken));

    [HttpPut("colors/{colorId:int}")]
    [Authorize(Policy = AppPolicies.RequireAdminRole)]
    public async Task<ActionResult<ProductColorDTO>> UpdateColor(int colorId, SaveProductColorDTO request,
        CancellationToken cancellationToken) =>
        Ok(await _productService.UpdateColorAsync(colorId, request, cancellationToken));

    [HttpPatch("{productId:int}/presentations/{presentationId:int}/color")]
    public async Task<IActionResult> UpdatePresentationColor(int productId, int presentationId,
        UpdatePresentationColorDTO request, CancellationToken cancellationToken)
    {
        await _productService.UpdatePresentationColorAsync(productId, presentationId, request.ColorId, cancellationToken);
        return NoContent();
    }

    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] ProductQueryDTO query)
    {
        var content = await _productService.ExportAsync(query);
        var fileName = $"products-{DateTime.UtcNow:yyyyMMddHHmmss}.xlsx";

        return File(
            content,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            fileName);
    }

    [HttpGet("{productId:int}")]
    public async Task<ActionResult<ProductDTO>> GetById(int productId)
    {
        var productVariant = await _productService.GetByIdAsync(productId);
        return Ok(productVariant);
    }

    [HttpPatch("{productId:int}/variants/{productVariantId:int}/price")]
    public async Task<IActionResult> UpdatePrice(
        int productId,
        int productVariantId,
        UpdateProductPriceDTO request)
    {
        await _productService.UpdatePriceAsync(productId, productVariantId, request);
        return NoContent();
    }

    [HttpPatch("{productId:int}/price")]
    public async Task<IActionResult> UpdateProductPrice(
        int productId,
        UpdateProductPriceDTO request)
    {
        await _productService.UpdatePriceForProductAsync(productId, request);
        return NoContent();
    }

    [HttpPatch("{productId:int}/presentations/{productPresentationId:int}/price")]
    public async Task<IActionResult> UpdatePresentationPrice(
        int productId,
        int productPresentationId,
        UpdateProductPriceDTO request)
    {
        await _productService.UpdatePriceForPresentationAsync(productId, productPresentationId, request);
        return NoContent();
    }

    [HttpGet("{productId:int}/images")]
    public async Task<ActionResult<IReadOnlyCollection<ProductImageDTO>>> GetImages(
        int productId,
        [FromQuery] int? productPresentationId,
        CancellationToken cancellationToken)
    {
        var images = await _productImageService.GetAllAsync(productId, productPresentationId, cancellationToken);
        return Ok(images);
    }
    [HttpGet("{productId:int}/images/{imageId:int}")]
    public async Task<ActionResult<ProductImageDTO>> GetImageById(int productId, int imageId, CancellationToken cancellationToken)
    {
        var image = await _productImageService.GetByIdAsync(productId, imageId, cancellationToken);
        return Ok(image);
    }

    [HttpPost("{productId:int}/images")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit((4 * 1024 * 1024) + (64 * 1024))]
    public async Task<ActionResult<ProductImageDTO>> UploadImage(
        int productId,
        [FromQuery] int? productPresentationId,
        IFormFile file,
        [FromForm] bool? isPrimary,
        CancellationToken cancellationToken)
    {
        await using var content = file.OpenReadStream();
        var image = await _productImageService.UploadAsync(productId, productPresentationId, content, file.ContentType, isPrimary, cancellationToken);
        return CreatedAtAction(nameof(GetImageById), new { productId, imageId = image.Id }, image);
    }

    [HttpPut("{productId:int}/images")]
    public async Task<ActionResult<IReadOnlyCollection<ProductImageDTO>>> UpdateImages(
        int productId,
        UpdateProductImagesDTO request,
        CancellationToken cancellationToken)
    {
        var images = await _productImageService.UpdateAsync(productId, request, cancellationToken);
        return Ok(images);
    }

    [HttpDelete("{productId:int}/images/{imageId:int}")]
    public async Task<IActionResult> DeleteImage(int productId, int imageId, CancellationToken cancellationToken)
    {
        await _productImageService.DeleteAsync(productId, imageId, cancellationToken);
        return NoContent();
    }

    [HttpGet("{productId:int}/inventory-movements")]
    public async Task<IActionResult> GetInventoryMovements(int productId, CancellationToken cancellationToken,
        [FromQuery] bool includeVariants = false)
    {
        if (includeVariants)
            return Ok(await _productService.GetInventoryHistoryAsync(productId, cancellationToken));

        var movements = await _productService.GetInventoryMovementsAsync(productId);
        return Ok(movements);
    }

    [HttpGet("{productId:int}/variants/{productVariantId:int}/inventory-movements")]
    public async Task<ActionResult<IEnumerable<ProductInventoryMovementDTO>>> GetVariantInventoryMovements(int productId, int productVariantId)
    {
        var movements = await _productService.GetInventoryMovementsAsync(productId, productVariantId);
        return Ok(movements);
    }
}
