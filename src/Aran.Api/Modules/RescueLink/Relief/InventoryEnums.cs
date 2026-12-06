namespace Aran.Api.Modules.RescueLink.Relief;

// Provisional values; confirm workflow semantics during integration.
public enum InventoryAllocationStatus
{
    Pending,
    Allocated,
    Fulfilled,
    Cancelled
}

// Provisional values; confirm workflow semantics during integration.
public enum InventoryTransferStatus
{
    Pending,
    InTransit,
    Received,
    Cancelled
}

// Provisional values; confirm transaction semantics during integration.
public enum InventoryTransactionType
{
    Receipt,
    Allocation,
    AllocationRelease,
    Distribution,
    TransferOut,
    TransferIn,
    Adjustment
}
