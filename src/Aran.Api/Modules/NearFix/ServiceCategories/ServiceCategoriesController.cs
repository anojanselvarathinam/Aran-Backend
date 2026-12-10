using System.Linq.Expressions;
using Aran.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.ServiceCategories;

[ApiController]
[Route("api/nearfix/service-categories")]
[ServiceCategoryDatabaseException]
public class ServiceCategoriesController : ControllerBase
{
    private readonly AranDbContext _dbContext;

    private static readonly Expression<Func<ServiceCategory, ServiceCategoryResponse>> Projection =
        category => new ServiceCategoryResponse(
            category.CategoryId, category.Name, category.Description,
            category.IsActive, category.CreatedAt, category.UpdatedAt);

    public ServiceCategoriesController(AranDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    [HttpGet]
    public async Task<ActionResult<List<ServiceCategoryResponse>>> List(
        CancellationToken cancellationToken,
        [FromQuery] bool includeInactive = false)
    {
        if (includeInactive)
        {
            if (!await IsAdmin()) { return AdminRequired(); }
        }

        return await _dbContext.ServiceCategories.AsNoTracking()
            .Where(category => includeInactive || category.IsActive)
            .OrderBy(category => category.Name)
            .ThenBy(category => category.CategoryId)
            .Select(Projection)
            .ToListAsync(cancellationToken);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ServiceCategoryResponse>> GetById(
        Guid id,
        CancellationToken cancellationToken,
        [FromQuery] bool includeInactive = false)
    {
        if (includeInactive)
        {
            if (!await IsAdmin()) { return AdminRequired(); }
        }

        var category = await _dbContext.ServiceCategories.AsNoTracking()
            .Where(category => category.CategoryId == id && (includeInactive || category.IsActive))
            .Select(Projection)
            .SingleOrDefaultAsync(cancellationToken);

        return category is null ? CategoryNotFound() : Ok(category);
    }

    [HttpPost]
    [Authorize(Policy = AdminPolicy)]
    public async Task<ActionResult<ServiceCategoryResponse>> Create(
        SaveServiceCategoryRequest request, CancellationToken cancellationToken)
    {
        var name = request.Name.Trim();
        if (await NameExists(name, null, cancellationToken))
        {
            return DuplicateName();
        }

        var now = DateTime.UtcNow;
        var category = new ServiceCategory
        {
            CategoryId = Guid.NewGuid(),
            Name = name,
            Description = request.Description,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        _dbContext.ServiceCategories.Add(category);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return CreatedAtAction(nameof(GetById), new { id = category.CategoryId }, ToResponse(category));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = AdminPolicy)]
    public async Task<ActionResult<ServiceCategoryResponse>> Update(
        Guid id, SaveServiceCategoryRequest request, CancellationToken cancellationToken)
    {
        var category = await _dbContext.ServiceCategories
            .SingleOrDefaultAsync(category => category.CategoryId == id, cancellationToken);
        if (category is null)
        {
            return CategoryNotFound();
        }

        var name = request.Name.Trim();
        if (await NameExists(name, id, cancellationToken))
        {
            return DuplicateName();
        }

        category.Name = name;
        category.Description = request.Description;
        category.UpdatedAt = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync(cancellationToken);

        return Ok(ToResponse(category));
    }

    [HttpPatch("{id:guid}/status")]
    [Authorize(Policy = AdminPolicy)]
    public async Task<ActionResult<ServiceCategoryResponse>> SetStatus(
        Guid id, SetServiceCategoryStatusRequest request, CancellationToken cancellationToken)
    {
        var category = await _dbContext.ServiceCategories
            .SingleOrDefaultAsync(category => category.CategoryId == id, cancellationToken);
        if (category is null)
        {
            return CategoryNotFound();
        }

        category.IsActive = request.IsActive!.Value;
        category.UpdatedAt = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync(cancellationToken);

        return Ok(ToResponse(category));
    }

    private Task<bool> NameExists(string name, Guid? excludedId, CancellationToken cancellationToken)
    {
        // Equality uses the existing PostgreSQL case-insensitive name collation.
        // The unique index also protects against concurrent create/update requests.
        return _dbContext.ServiceCategories.AnyAsync(
            category => category.Name == name
                && (!excludedId.HasValue || category.CategoryId != excludedId.Value),
            cancellationToken);
    }

    private const string AdminPolicy = "SharedAdmin";

    // Inactive categories are management data: only a verified shared admin may read them.
    private async Task<bool> IsAdmin()
    {
        var authorization = HttpContext.RequestServices.GetService<IAuthorizationService>();
        return authorization is not null
            && (await authorization.AuthorizeAsync(User, AdminPolicy)).Succeeded;
    }

    private ObjectResult AdminRequired() => Problem(
        statusCode: StatusCodes.Status403Forbidden,
        title: "Administrator access is required.");

    private ObjectResult CategoryNotFound() => Problem(
        statusCode: StatusCodes.Status404NotFound,
        title: "Service category not found.");

    private ObjectResult DuplicateName() => Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "A service category with this name already exists.");

    private static ServiceCategoryResponse ToResponse(ServiceCategory category) => new(
        category.CategoryId, category.Name, category.Description,
        category.IsActive, category.CreatedAt, category.UpdatedAt);
}
