namespace Aran.Api.Infrastructure.Auditing;

/// <summary>
/// Lightweight structured audit helper for RescueLink admin mutations.
/// Does not replace a shared platform audit store.
/// </summary>
public interface IModuleAudit
{
    void Record(string module, string action, string actor, string? resourceId = null, string? detail = null);
}

public sealed class LoggerModuleAudit(ILogger<LoggerModuleAudit> logger) : IModuleAudit
{
    public void Record(string module, string action, string actor, string? resourceId = null, string? detail = null)
    {
        // Never log secrets, AdminNotes content, or precise private victim locations.
        logger.LogInformation(
            "Audit module={Module} action={Action} actor={Actor} resourceId={ResourceId} detail={Detail}",
            module,
            action,
            actor,
            resourceId,
            detail);
    }
}
