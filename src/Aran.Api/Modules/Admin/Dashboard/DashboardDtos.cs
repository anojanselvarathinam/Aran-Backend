namespace Aran.Api.Modules.Admin.Dashboard;

public record StatusCountDto(string Status, int Count);

public record DashboardSummaryDto(
    int ReliefRequests,
    IReadOnlyList<StatusCountDto> ReliefByStatus,
    int PublishedDisasters,
    int VerifiedOpenShelters,
    object? Sos,
    IReadOnlyList<string> UnavailableDatasets,
    string Notes);
