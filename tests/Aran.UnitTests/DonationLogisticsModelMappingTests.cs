using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Aran.UnitTests;

public sealed class DonationLogisticsModelMappingTests
{
    private static IModel CreateModel()
    {
        var options = new DbContextOptionsBuilder<AranDbContext>().UseNpgsql().Options;
        using var context = new AranDbContext(options);
        return context.GetService<IDesignTimeModel>().Model;
    }

    [Fact]
    public void Model_RegistersAllDonationLogisticsEntities()
    {
        var model = CreateModel();
        var names = new[]
        {
            "Donation", "DonationItem", "DonationStatusHistory",
            "ReliefHub", "InventoryItem", "InventoryReceipt", "InventoryAllocation", "InventoryTransfer", "InventoryTransaction",
            "ReliefDelivery", "DeliveryAssignment", "DeliveryItem", "DeliveryStatusHistory", "DeliveryConfirmation",
            "RequestScreeningResult", "RequestScreeningFlag", "RequestScreeningReview",
            "PickupCredential"
        };

        foreach (var name in names)
            Assert.NotNull(model.GetEntityTypes().SingleOrDefault(x => x.ClrType.Name == name));
    }

    [Fact]
    public void Model_ConfiguresPrimaryKeysAndNonconflictingTableNames()
    {
        var model = CreateModel();
        var entities = model.GetEntityTypes().Where(x => x.ClrType.Namespace is
            "Aran.Api.Modules.RescueLink.Donations" or "Aran.Api.Modules.RescueLink.Relief" &&
            x.ClrType.Name is not "ReliefRequest" and not "ReliefRequestItem" and not "ReliefRequestStatusHistory").ToList();

        Assert.Equal(18, entities.Count);
        Assert.All(entities, entity => Assert.NotNull(entity.FindPrimaryKey()));
        Assert.Equal(entities.Count, entities.Select(x => (x.GetSchema(), x.GetTableName())).Distinct().Count());
    }

    [Fact]
    public void Model_PreservesAcceptedDecimalValuesAndProtectsStockQuantities()
    {
        var model = CreateModel();
        foreach (var (entityName, propertyNames, precision, scale) in new[]
        {
            ("DonationItem", new[] { "Quantity" }, 35, 28),
            ("InventoryItem", new[] { "AvailableQuantity", "ReservedQuantity", "DistributedQuantity" }, 57, 28),
            ("InventoryReceipt", new[] { "ReceivedQuantity" }, 35, 28),
            ("InventoryAllocation", new[] { "AllocatedQuantity" }, 35, 28),
            ("InventoryTransfer", new[] { "TransferQuantity" }, 35, 28),
            ("InventoryTransaction", new[] { "Quantity" }, 35, 28),
            ("InventoryTransaction", new[] { "AvailableQuantityBefore", "ReservedQuantityBefore", "DistributedQuantityBefore", "AvailableQuantityAfter", "ReservedQuantityAfter", "DistributedQuantityAfter" }, 57, 28),
            ("DeliveryItem", new[] { "PlannedQuantity", "PickedUpQuantity", "ConfirmedReceivedQuantity" }, 35, 28),
            ("DeliveryConfirmation", new[] { "ConfirmedReceivedQuantity", "MissingQuantity" }, 35, 28)
        })
        {
            var entity = model.GetEntityTypes().Single(x => x.ClrType.Name == entityName);
            foreach (var propertyName in propertyNames)
            {
                var property = entity.FindProperty(propertyName)!;
                Assert.Equal(precision, property.GetPrecision());
                Assert.Equal(scale, property.GetScale());
            }
        }

        foreach (var entityName in new[] { "Donation", "ReliefHub" })
        {
            var entity = model.GetEntityTypes().Single(x => x.ClrType.Name == entityName);
            foreach (var propertyName in entityName == "Donation"
                ? new[] { "CollectionLatitude", "CollectionLongitude" }
                : new[] { "Latitude", "Longitude" })
            {
                Assert.Equal(31, entity.FindProperty(propertyName)!.GetPrecision());
                Assert.Equal(28, entity.FindProperty(propertyName)!.GetScale());
            }
        }

        Assert.Contains(model.GetEntityTypes().Single(x => x.ClrType.Name == "InventoryItem").GetCheckConstraints(), x => x.Name == "CK_InventoryItems_NonnegativeBalances");
        Assert.Contains(model.GetEntityTypes().Single(x => x.ClrType.Name == "DeliveryItem").GetCheckConstraints(), x => x.Name == "CK_DeliveryItems_Quantities");
    }

    [Fact]
    public void Model_MapsSharedRelationshipsAndNullableReferencesWithoutInventingSos()
    {
        var model = CreateModel();
        var receipt = model.GetEntityTypes().Single(x => x.ClrType.Name == "InventoryReceipt");
        Assert.Contains(receipt.GetForeignKeys(), x => x.PrincipalEntityType.ClrType.Name == "Donation" && x.DeleteBehavior == DeleteBehavior.Restrict);
        Assert.Contains(receipt.GetForeignKeys(), x => x.PrincipalEntityType.ClrType.Name == "DonationItem"
            && x.Properties.Select(p => p.Name).SequenceEqual(["DonationId", "DonationItemId"])
            && x.DeleteBehavior == DeleteBehavior.Restrict);
        Assert.Contains(receipt.GetForeignKeys(), x => x.PrincipalEntityType.ClrType.Name == "InventoryItem"
            && x.Properties.Select(p => p.Name).SequenceEqual(["ReliefHubId", "InventoryItemId"])
            && x.DeleteBehavior == DeleteBehavior.Restrict);
        Assert.Contains(receipt.GetForeignKeys(), x => x.PrincipalEntityType.ClrType.Name == "User" && x.DeleteBehavior == DeleteBehavior.Restrict);

        var allocation = model.GetEntityTypes().Single(x => x.ClrType.Name == "InventoryAllocation");
        Assert.Contains(allocation.GetForeignKeys(), x => x.PrincipalEntityType.ClrType.Name == "ReliefRequest");
        var transfer = model.GetEntityTypes().Single(x => x.ClrType.Name == "InventoryTransfer");
        Assert.Contains(transfer.GetForeignKeys(), x => x.PrincipalEntityType.ClrType.Name == "InventoryItem"
            && x.Properties.Select(p => p.Name).SequenceEqual(["SourceReliefHubId", "SourceInventoryItemId"]));

        var delivery = model.GetEntityTypes().Single(x => x.ClrType.Name == "ReliefDelivery");
        Assert.True(delivery.FindProperty("DonationId")!.IsNullable);
        Assert.True(delivery.FindProperty("InventoryTransferId")!.IsNullable);
        Assert.True(delivery.FindProperty("DestinationShelterId")!.IsNullable);
        Assert.Contains(delivery.GetForeignKeys(), x => x.PrincipalEntityType.ClrType.Name == "Shelter");

        var result = model.GetEntityTypes().Single(x => x.ClrType.Name == "RequestScreeningResult");
        Assert.DoesNotContain(result.GetForeignKeys(), x => x.PrincipalEntityType.ClrType.Name.Contains("Sos", StringComparison.OrdinalIgnoreCase));
        Assert.False(result.FindProperty("RequestId")!.IsNullable);
    }

    [Fact]
    public void Model_DefinesNormalizedIdempotencyIndexesAndDatabaseChecks()
    {
        var model = CreateModel();
        var receipt = model.GetEntityTypes().Single(x => x.ClrType.Name == "InventoryReceipt");
        Assert.Contains(receipt.GetIndexes(), x => x.IsUnique && x.GetDatabaseName() == "UX_InventoryReceipts_OperationReferenceKey");
        var receiptKey = receipt.FindProperty("ReceiptOperationReferenceKey")!;
        Assert.False(receiptKey.IsShadowProperty());
        Assert.Equal(typeof(byte[]), receiptKey.ClrType);
        Assert.Equal("bytea", receiptKey.GetColumnType());
        Assert.Null(receiptKey.GetComputedColumnSql());
        Assert.Contains(receipt.GetIndexes(), x => x.IsUnique && x.Properties.Single().Name == "ReceiptOperationReferenceKey");

        var confirmation = model.GetEntityTypes().Single(x => x.ClrType.Name == "DeliveryConfirmation");
        Assert.Contains(confirmation.GetIndexes(), x => x.IsUnique && x.GetDatabaseName() == "UX_DeliveryConfirmations_Delivery_Operation_Item");
        var confirmationKey = confirmation.FindProperty("ConfirmationOperationReferenceKey")!;
        Assert.False(confirmationKey.IsShadowProperty());
        Assert.Equal(typeof(byte[]), confirmationKey.ClrType);
        Assert.Equal("bytea", confirmationKey.GetColumnType());
        Assert.Null(confirmationKey.GetComputedColumnSql());
        Assert.Equal(new[] { "DeliveryId", "ConfirmationOperationReferenceKey", "DeliveryItemId" },
            confirmation.GetIndexes().Single(x => x.GetDatabaseName() == "UX_DeliveryConfirmations_Delivery_Operation_Item").Properties.Select(x => x.Name));

        var assignment = model.GetEntityTypes().Single(x => x.ClrType.Name == "DeliveryAssignment");
        Assert.Contains(assignment.GetIndexes(), x => x.IsUnique && x.GetDatabaseName() == "UX_DeliveryAssignments_OneActivePerDelivery");

        var screening = model.GetEntityTypes().Single(x => x.ClrType.Name == "RequestScreeningResult");
        Assert.Contains(screening.GetIndexes(), x => x.GetDatabaseName() == "IX_RequestScreeningResults_PendingReview");
        Assert.Contains(screening.GetCheckConstraints(), x => x.Name == "CK_RequestScreeningResults_ReviewStatus");
    }
}
