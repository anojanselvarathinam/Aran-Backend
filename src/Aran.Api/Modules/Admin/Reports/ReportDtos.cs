namespace Aran.Api.Modules.Admin.Reports;

public record ReliefItemSummaryDto(
    string Category,
    string ItemName,
    string Unit,
    int RequestLines,
    decimal RequestedQuantity);

public record ReliefStatusSummaryDto(string Status, int Count);

public record ReliefReportDto(
    int RequestCount,
    IReadOnlyList<ReliefItemSummaryDto> ItemSummary,
    IReadOnlyList<ReliefStatusSummaryDto> StatusSummary,
    string Notes);
