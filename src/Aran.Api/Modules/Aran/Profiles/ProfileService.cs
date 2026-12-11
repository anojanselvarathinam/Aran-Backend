using System.ComponentModel.DataAnnotations;
using Aran.Api.DTOs;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Services;

public sealed class ProfileService(AranDbContext db, TimeProvider clock, IHttpContextAccessor httpContext) : IProfileService
{
    public Task<ProfileResponse?> GetAsync(CancellationToken cancellationToken = default)
        => ReadAsync(OwnerId(), cancellationToken);

    public async Task<ProfileResponse?> UpdateAsync(UpdateProfileRequest request, CancellationToken cancellationToken = default)
    {
        var owner = OwnerId();
        Validate(request);
        var now = clock.GetUtcNow();
        var mobile = RegistrationService.NormalizeMobile(request.MobileNumber);
        // A single owner-scoped statement updates only the permitted fields. It does not
        // flush unrelated tracked changes and participates in any caller transaction.
        var count = await Owned(owner).ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.DisplayName, request.DisplayName)
            .SetProperty(x => x.MobileNumber, x => mobile ?? x.MobileNumber)
            .SetProperty(x => x.UpdatedAt, now), cancellationToken);
        return count == 0 ? null : await ReadAsync(owner, cancellationToken);
    }

    public async Task<ProfileResponse?> UpdateImageAsync(UpdateProfileImageRequest request, CancellationToken cancellationToken = default)
    {
        var owner = OwnerId();
        Validate(request);
        var now = clock.GetUtcNow();
        var count = await Owned(owner).ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.ProfileImageUrl, request.ProfileImageUrl)
            .SetProperty(x => x.UpdatedAt, now), cancellationToken);
        return count == 0 ? null : await ReadAsync(owner, cancellationToken);
    }

    private IQueryable<UserProfile> Owned(Guid owner) => db.UserProfiles.Where(x => x.UserId == owner);

    private Task<ProfileResponse?> ReadAsync(Guid owner, CancellationToken cancellationToken)
        => Owned(owner).AsNoTracking().Select(x => new ProfileResponse(
            x.DisplayName, x.ProfileImageUrl, x.CreatedAt, x.UpdatedAt)).SingleOrDefaultAsync(cancellationToken);

    private Guid OwnerId()
    {
        var subjects = httpContext.HttpContext?.User.Identities.Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll("sub")).ToArray();
        if (subjects is not { Length: 1 } || !Guid.TryParse(subjects[0].Value, out var id) || id == Guid.Empty)
            throw new UnauthorizedAccessException("A valid authenticated subject is required.");
        return id;
    }

    private static void Validate(object request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validator.ValidateObject(request, new ValidationContext(request), validateAllProperties: true);
    }
}
