using Aran.Api.DTOs;

namespace Aran.Api.Services;

public interface IRoleCatalog
{
    Task<RoleResponse[]> GetAsync(CancellationToken cancellationToken = default);
}

public interface IRoleManagementService
{
    Task<AssignedRoleResponse[]> GetAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<AssignedRoleResponse> AssignAsync(Guid userId, AssignRoleRequest request, CancellationToken cancellationToken = default);
    Task RemoveAsync(Guid userId, Guid roleId, CancellationToken cancellationToken = default);
}

public interface IDonorSelfActivation
{
    // BRD: Donor is self-activated by an active normal user; no admin approval is required.
    Task<AssignedRoleResponse> ActivateDonorAsync(CancellationToken cancellationToken = default);
}

public sealed class RoleManagementConflictException(string message) : Exception(message);
public sealed class RoleManagementNotFoundException : Exception;
