using System.ComponentModel.DataAnnotations;
using Aran.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.Providers;

public sealed class UpdateMyProviderProfileRequest
{
    /// <summary>Service category names (e.g. "Painting"). Null keeps the current categories.</summary>
    [MinLength(1), MaxLength(20)]
    public string[]? CategoryNames { get; init; }

    /// <summary>Null keeps the current experience.</summary>
    [Range(0, 60)]
    public int? ExperienceYears { get; init; }

    /// <summary>Null keeps the current description; empty clears it.</summary>
    [StringLength(1000)]
    public string? Description { get; init; }

    /// <summary>Optional new provider name, shown to customers and admins. Null keeps the current name.</summary>
    [StringLength(100)]
    public string? DisplayName { get; init; }
}

public sealed record MyProviderProfileResponse(Guid ProviderId, string DisplayName,
    IReadOnlyList<ProviderCategoryResponse> Categories, int ExperienceYears, string? Description);

/// <summary>The signed-in provider edits the services (categories), experience and description
/// they gave at registration.</summary>
[ApiController, Route("api/providers/me/profile")]
[Authorize(Policy = "NearFixServiceProvider")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProviderProfileController(AranDbContext db, TimeProvider clock) : ControllerBase
{
    [HttpPut]
    public async Task<ActionResult<MyProviderProfileResponse>> Update([FromBody] UpdateMyProviderProfileRequest request,
        CancellationToken ct)
    {
        var subjects = User.Identities.Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var userId) || userId == Guid.Empty)
            return Unauthorized();

        var provider = await db.Providers.Include(x => x.Categories)
            .SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (provider is null) return NotFound(new { message = "Provider profile not found." });

        static string Key(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        if (request.CategoryNames is not null)
        {
            var wanted = request.CategoryNames.Select(Key).Where(x => x.Length > 0).ToHashSet();
            var categories = (await db.ServiceCategories.AsNoTracking().Where(x => x.IsActive).ToArrayAsync(ct))
                .Where(x => wanted.Contains(Key(x.Name))).ToArray();
            if (categories.Length == 0)
                return BadRequest(new { message = "Select at least one valid service." });

            var wantedIds = categories.Select(x => x.CategoryId).ToHashSet();
            foreach (var existing in provider.Categories.Where(x => !wantedIds.Contains(x.CategoryId)).ToArray())
                provider.Categories.Remove(existing);
            foreach (var id in wantedIds.Where(id => provider.Categories.All(x => x.CategoryId != id)))
                provider.Categories.Add(new ProviderCategory { ProviderId = provider.ProviderId, CategoryId = id });
        }

        if (request.ExperienceYears is int years) provider.ExperienceYears = years;
        if (request.Description is not null)
        {
            var description = request.Description.Trim();
            provider.Description = description.Length == 0 ? null : description;
        }
        var displayName = request.DisplayName?.Trim();
        if (!string.IsNullOrEmpty(displayName)) provider.DisplayName = displayName;
        provider.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);

        return Ok(new MyProviderProfileResponse(provider.ProviderId, provider.DisplayName,
            await db.ProviderCategories.AsNoTracking().Where(x => x.ProviderId == provider.ProviderId)
                .Join(db.ServiceCategories, pc => pc.CategoryId, c => c.CategoryId,
                    (pc, c) => new ProviderCategoryResponse(c.CategoryId, c.Name)).ToArrayAsync(ct),
            provider.ExperienceYears, provider.Description));
    }
}
