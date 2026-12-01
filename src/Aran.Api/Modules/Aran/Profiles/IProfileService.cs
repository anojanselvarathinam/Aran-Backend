using Aran.Api.DTOs;

namespace Aran.Api.Services;

public interface IProfileService
{
    Task<ProfileResponse?> GetAsync(CancellationToken cancellationToken = default);
    Task<ProfileResponse?> UpdateAsync(UpdateProfileRequest request, CancellationToken cancellationToken = default);
    Task<ProfileResponse?> UpdateImageAsync(UpdateProfileImageRequest request, CancellationToken cancellationToken = default);
}
