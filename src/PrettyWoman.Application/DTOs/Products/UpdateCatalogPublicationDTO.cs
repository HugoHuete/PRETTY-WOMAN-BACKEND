using System.Text.Json.Serialization;

namespace PrettyWoman.Application.DTOs.Products;

public sealed record UpdateCatalogPublicationDTO([property: JsonRequired] bool IsPublishedInCatalog);
