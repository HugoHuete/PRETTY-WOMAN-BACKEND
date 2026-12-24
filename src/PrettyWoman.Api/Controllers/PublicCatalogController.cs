using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using PrettyWoman.Application.DTOs.PublicCatalog;
using PrettyWoman.Application.Services;

namespace PrettyWoman.Api.Controllers;

[ApiController]
[AllowAnonymous]
[EnableCors("PublicCatalog")]
[Route("api/v1/catalog")]
public sealed class PublicCatalogController(PublicCatalogService catalog) : ControllerBase
{
    [HttpGet("new-collection")]
    public Task<IReadOnlyList<CatalogProductDTO>> NewCollection([FromQuery] CatalogQueryDTO query, CancellationToken cancellationToken) =>
        catalog.NewCollectionAsync(query, cancellationToken);

    [HttpGet("recommendations")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<IReadOnlyList<CatalogProductDTO>>> Recommendations(
        [FromQuery] int[] presentationIds, CancellationToken cancellationToken)
    {
        if (presentationIds.Length is < 1 or > 60 || presentationIds.Any(id => id <= 0) ||
            presentationIds.Distinct().Count() != presentationIds.Length)
        {
            return BadRequest(new { message = "Selecciona entre 1 y 60 presentaciones distintas." });
        }

        return Ok(await catalog.RecommendationsAsync(presentationIds, cancellationToken));
    }

    [HttpGet("products")]
    public Task<CatalogPageDTO> List([FromQuery] CatalogQueryDTO query, CancellationToken cancellationToken) =>
        catalog.ListAsync(query, cancellationToken);

    [HttpGet("products/{id:int}")]
    public async Task<ActionResult<CatalogDetailDTO>> Detail(int id, CancellationToken cancellationToken)
    {
        var product = await catalog.GetAsync(id, cancellationToken);
        return product is null ? NotFound() : Ok(product);
    }

    [HttpGet("filters")]
    public Task<CatalogFiltersDTO> Filters(CancellationToken cancellationToken) =>
        catalog.FiltersAsync(cancellationToken);
}
