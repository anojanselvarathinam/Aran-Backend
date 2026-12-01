using Aran.Api.DTOs;

namespace Aran.Api.Services;

public interface IRoleApplicationService
{
    Task<RoleApplicationResponse> CreateAsync(CreateRoleApplicationRequest request, CancellationToken cancellationToken = default);
    Task<RoleApplicationPage<RoleApplicationResponse>> GetMineAsync(RoleApplicationQuery query, CancellationToken cancellationToken = default);
    Task<RoleApplicationResponse?> GetMineAsync(Guid id, CancellationToken cancellationToken = default);
    Task<RoleApplicationResponse> WithdrawAsync(Guid id, CancellationToken cancellationToken = default);
}

public interface IRoleApplicationReviewService
{
    Task<RoleApplicationPage<AdminRoleApplicationResponse>> GetAsync(RoleApplicationQuery query, CancellationToken cancellationToken = default);
    Task<AdminRoleApplicationResponse> ApproveAsync(Guid id, ReviewRoleApplicationRequest request, CancellationToken cancellationToken = default);
    Task<AdminRoleApplicationResponse> RejectAsync(Guid id, ReviewRoleApplicationRequest request, CancellationToken cancellationToken = default);
}

public sealed class RoleApplicationConflictException(string message) : Exception(message);
public sealed class RoleApplicationNotFoundException() : Exception("Role application not found.");
