using Aran.Api.DTOs;

namespace Aran.Api.Services;

public interface IAuditLogWriter
{
    /// <summary>
    /// Validates and stages an audit record in the scoped AranDbContext; performs no database I/O.
    /// The returned ID identifies a pending record, not a committed record.
    /// </summary>
    /// <remarks>
    /// Derive the actor from trusted identity, never request-body identity. Use the same scoped
    /// context for business changes and call SaveChanges/SaveChangesAsync to persist both atomically.
    /// If the operation requires multiple saves, the caller must own an explicit transaction and
    /// commit only after all steps succeed. Dispose the scope after rollback/failure rather than
    /// reusing tracked state. Disposing without saving discards the staged record.
    /// </remarks>
    Guid Stage(AuditLogWriteRequest request, CancellationToken cancellationToken = default);
}

public interface IAuditLogReader
{
    Task<AuditLogPage> GetAsync(AuditLogQuery query, CancellationToken cancellationToken = default);
    Task<AuditLogResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
}
