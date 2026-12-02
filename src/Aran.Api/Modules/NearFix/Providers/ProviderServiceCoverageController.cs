using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aran.Api.Modules.NearFix.Providers;

[ApiController, Route("api/providers/me/service-coverage"), ServiceCatalogException]
[Authorize(Policy = "NearFixServiceProvider")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProviderServiceCoverageController(IProviderServiceCoverage coverage) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ServiceCoverageResponse>> Get(CancellationToken ct)
        => Ok(await coverage.GetAsync(ct));

    [HttpPut]
    public async Task<ActionResult<ServiceCoverageResponse>> Put(SetServiceCoverageRequest request, CancellationToken ct)
        => Ok(await coverage.SetAsync(request, ct));
}
