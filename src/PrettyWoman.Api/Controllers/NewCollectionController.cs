using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PrettyWoman.Application.Common.Security;
using PrettyWoman.Application.DTOs.PublicCatalog;
using PrettyWoman.Application.Services;

namespace PrettyWoman.Api.Controllers;

[ApiController]
[Route("api/v1/products/new-collection")]
[Authorize(Policy = AppPolicies.RequireEmployeeRole)]
public sealed class NewCollectionController(PublicCatalogService catalog) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<CollectionPresentationDTO>> List([FromQuery] string? search, CancellationToken cancellationToken) =>
        catalog.CollectionPresentationsAsync(search, cancellationToken);

    [HttpPut]
    public async Task<IActionResult> Save([FromBody] int[] presentationIds, CancellationToken cancellationToken)
    {
        if (await catalog.SaveNewCollectionAsync(presentationIds, cancellationToken))
            return NoContent();

        return BadRequest(new ProblemDetails
        {
            Detail = $"Selecciona hasta {PublicCatalogService.NewCollectionLimit} presentaciones válidas y sin repetir."
        });
    }
}
