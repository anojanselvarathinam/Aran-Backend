using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRescueLinkDonationLogisticsAndScreening : Migration
    {
        private const string PublicSchemaGuard = """
            SET LOCAL search_path = public, pg_temp;
            DO $rescuelink_schema$
            BEGIN
                IF current_schema() IS DISTINCT FROM 'public'
                    OR to_regclass('public."__EFMigrationsHistory"') IS NULL
                    OR to_regclass('"__EFMigrationsHistory"') IS DISTINCT FROM to_regclass('public."__EFMigrationsHistory"')
                    OR to_regclass('"ReliefRequests"') IS DISTINCT FROM to_regclass('public."ReliefRequests"')
                    OR to_regclass('public."ReliefRequests"') IS NULL
                    OR to_regclass('"Shelters"') IS DISTINCT FROM to_regclass('public."Shelters"')
                    OR to_regclass('public."Shelters"') IS NULL THEN
                    RAISE EXCEPTION 'RescueLink requires public schema and its existing migration history, relief requests and shelters.';
                END IF;
                IF NOT EXISTS (SELECT 1 FROM public."__EFMigrationsHistory"
                    WHERE "MigrationId" = '20261204024312_AddNearFixQuotations') THEN
                    RAISE EXCEPTION 'RescueLink requires the preceding NearFix quotations migration.';
                END IF;
            END
            $rescuelink_schema$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(PublicSchemaGuard);

            migrationBuilder.CreateTable(
                name: "Donations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DonorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DonorName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    DonorPhone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    DonorEmail = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    CollectionAddress = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    CollectionLatitude = table.Column<decimal>(type: "numeric(31,28)", precision: 31, scale: 28, nullable: true),
                    CollectionLongitude = table.Column<decimal>(type: "numeric(31,28)", precision: 31, scale: 28, nullable: true),
                    DeliveryMethod = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ReviewReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Donations", x => x.Id);
                    table.CheckConstraint("CK_Donations_CoordinatesTogether", "(\"CollectionLatitude\" IS NULL) = (\"CollectionLongitude\" IS NULL)");
                    table.CheckConstraint("CK_Donations_DeliveryMethod", "\"DeliveryMethod\" BETWEEN 0 AND 1");
                    table.CheckConstraint("CK_Donations_LatitudeRange", "\"CollectionLatitude\" IS NULL OR \"CollectionLatitude\" BETWEEN -90 AND 90");
                    table.CheckConstraint("CK_Donations_LongitudeRange", "\"CollectionLongitude\" IS NULL OR \"CollectionLongitude\" BETWEEN -180 AND 180");
                    table.CheckConstraint("CK_Donations_Status", "\"Status\" BETWEEN 0 AND 6");
                    table.CheckConstraint("CK_Donations_Timestamps", "\"UpdatedAtUtc\" >= \"CreatedAtUtc\"");
                    table.ForeignKey(
                        name: "FK_Donations_Users_DonorUserId",
                        column: x => x.DonorUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReliefHubs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    District = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Latitude = table.Column<decimal>(type: "numeric(31,28)", precision: 31, scale: 28, nullable: true),
                    Longitude = table.Column<decimal>(type: "numeric(31,28)", precision: 31, scale: 28, nullable: true),
                    ContactName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    ContactPhone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    ContactEmail = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReliefHubs", x => x.Id);
                    table.CheckConstraint("CK_ReliefHubs_CoordinatesTogether", "(\"Latitude\" IS NULL) = (\"Longitude\" IS NULL)");
                    table.CheckConstraint("CK_ReliefHubs_LatitudeRange", "\"Latitude\" IS NULL OR \"Latitude\" BETWEEN -90 AND 90");
                    table.CheckConstraint("CK_ReliefHubs_LongitudeRange", "\"Longitude\" IS NULL OR \"Longitude\" BETWEEN -180 AND 180");
                    table.CheckConstraint("CK_ReliefHubs_Timestamps", "\"UpdatedAtUtc\" >= \"CreatedAtUtc\"");
                });

            migrationBuilder.CreateTable(
                name: "RequestScreeningResults",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestType = table.Column<int>(type: "integer", nullable: false),
                    Outcome = table.Column<int>(type: "integer", nullable: false),
                    ReviewStatus = table.Column<int>(type: "integer", nullable: false),
                    RuleSetVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AnalyzedByActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AnalyzedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReviewedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequestScreeningResults", x => x.Id);
                    table.CheckConstraint("CK_RequestScreeningResults_Outcome", "\"Outcome\" BETWEEN 0 AND 2");
                    table.CheckConstraint("CK_RequestScreeningResults_RequestType", "\"RequestType\" BETWEEN 0 AND 1");
                    table.CheckConstraint("CK_RequestScreeningResults_ReviewedAt", "\"ReviewedAtUtc\" IS NULL OR \"ReviewedAtUtc\" >= \"AnalyzedAtUtc\"");
                    table.CheckConstraint("CK_RequestScreeningResults_ReviewStatus", "\"ReviewStatus\" BETWEEN 0 AND 2");
                    table.ForeignKey(
                        name: "FK_RequestScreeningResults_Users_AnalyzedByActorUserId",
                        column: x => x.AnalyzedByActorUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DonationItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DonationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Category = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(35,28)", precision: 35, scale: 28, nullable: false),
                    UnitOfMeasurement = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DonationItems", x => x.Id);
                    table.UniqueConstraint("AK_DonationItems_DonationId_Id", x => new { x.DonationId, x.Id });
                    table.CheckConstraint("CK_DonationItems_Category", "\"Category\" BETWEEN 0 AND 7");
                    table.CheckConstraint("CK_DonationItems_Quantity", "\"Quantity\" > 0 AND \"Quantity\" <= 1000000");
                    table.ForeignKey(
                        name: "FK_DonationItems_Donations_DonationId",
                        column: x => x.DonationId,
                        principalTable: "Donations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DonationStatusHistory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DonationId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreviousStatus = table.Column<int>(type: "integer", nullable: true),
                    NewStatus = table.Column<int>(type: "integer", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    TimestampUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DonationStatusHistory", x => x.Id);
                    table.CheckConstraint("CK_DonationStatusHistory_Statuses", "\"NewStatus\" BETWEEN 0 AND 6 AND (\"PreviousStatus\" IS NULL OR \"PreviousStatus\" BETWEEN 0 AND 6)");
                    table.ForeignKey(
                        name: "FK_DonationStatusHistory_Donations_DonationId",
                        column: x => x.DonationId,
                        principalTable: "Donations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DonationStatusHistory_Users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReliefHubId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Category = table.Column<int>(type: "integer", nullable: false),
                    UnitOfMeasurement = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    AvailableQuantity = table.Column<decimal>(type: "numeric(57,28)", precision: 57, scale: 28, nullable: false),
                    ReservedQuantity = table.Column<decimal>(type: "numeric(57,28)", precision: 57, scale: 28, nullable: false),
                    DistributedQuantity = table.Column<decimal>(type: "numeric(57,28)", precision: 57, scale: 28, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryItems", x => x.Id);
                    table.UniqueConstraint("AK_InventoryItems_ReliefHubId_Id", x => new { x.ReliefHubId, x.Id });
                    table.CheckConstraint("CK_InventoryItems_Category", "\"Category\" BETWEEN 0 AND 7");
                    table.CheckConstraint("CK_InventoryItems_NonnegativeBalances", "\"AvailableQuantity\" >= 0 AND \"ReservedQuantity\" >= 0 AND \"DistributedQuantity\" >= 0");
                    table.ForeignKey(
                        name: "FK_InventoryItems_ReliefHubs_ReliefHubId",
                        column: x => x.ReliefHubId,
                        principalTable: "ReliefHubs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RequestScreeningFlags",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ScreeningResultId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<int>(type: "integer", nullable: false),
                    Severity = table.Column<int>(type: "integer", nullable: false),
                    Explanation = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    RelatedRequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    DetectedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequestScreeningFlags", x => x.Id);
                    table.CheckConstraint("CK_RequestScreeningFlags_Severity", "\"Severity\" BETWEEN 0 AND 2");
                    table.CheckConstraint("CK_RequestScreeningFlags_Type", "\"Type\" BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_ScreeningFlags_Results_ScreeningResultId",
                        column: x => x.ScreeningResultId,
                        principalTable: "RequestScreeningResults",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RequestScreeningReviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ScreeningResultId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReviewerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Decision = table.Column<int>(type: "integer", nullable: false),
                    ReviewReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    ReviewedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequestScreeningReviews", x => x.Id);
                    table.CheckConstraint("CK_RequestScreeningReviews_Decision", "\"Decision\" BETWEEN 0 AND 2");
                    table.ForeignKey(
                        name: "FK_ScreeningReviews_Results_ScreeningResultId",
                        column: x => x.ScreeningResultId,
                        principalTable: "RequestScreeningResults",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RequestScreeningReviews_Users_ReviewerUserId",
                        column: x => x.ReviewerUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryAllocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    InventoryItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReliefRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    AllocatedQuantity = table.Column<decimal>(type: "numeric(35,28)", precision: 35, scale: 28, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    AllocatingActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryAllocations", x => x.Id);
                    table.UniqueConstraint("AK_InventoryAllocations_Id_InventoryItemId", x => new { x.Id, x.InventoryItemId });
                    table.CheckConstraint("CK_InventoryAllocations_Quantity", "\"AllocatedQuantity\" > 0 AND \"AllocatedQuantity\" <= 1000000");
                    table.CheckConstraint("CK_InventoryAllocations_Status", "\"Status\" BETWEEN 0 AND 3");
                    table.CheckConstraint("CK_InventoryAllocations_Timestamps", "\"UpdatedAtUtc\" >= \"CreatedAtUtc\"");
                    table.ForeignKey(
                        name: "FK_InventoryAllocations_InventoryItems_InventoryItemId",
                        column: x => x.InventoryItemId,
                        principalTable: "InventoryItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryAllocations_ReliefRequests_ReliefRequestId",
                        column: x => x.ReliefRequestId,
                        principalTable: "ReliefRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryAllocations_Users_AllocatingActorUserId",
                        column: x => x.AllocatingActorUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReliefHubId = table.Column<Guid>(type: "uuid", nullable: false),
                    InventoryItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    DonationId = table.Column<Guid>(type: "uuid", nullable: false),
                    DonationItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReceivedQuantity = table.Column<decimal>(type: "numeric(35,28)", precision: 35, scale: 28, nullable: false),
                    ReceivingActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReceiptOperationReference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ReceiptOperationReferenceKey = table.Column<byte[]>(type: "bytea", nullable: false),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ReceivedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryReceipts", x => x.Id);
                    table.CheckConstraint("CK_InventoryReceipts_Quantity", "\"ReceivedQuantity\" > 0 AND \"ReceivedQuantity\" <= 1000000");
                    table.ForeignKey(
                        name: "FK_InventoryReceipts_Donation_DonationItem",
                        columns: x => new { x.DonationId, x.DonationItemId },
                        principalTable: "DonationItems",
                        principalColumns: new[] { "DonationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryReceipts_Donations_DonationId",
                        column: x => x.DonationId,
                        principalTable: "Donations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryReceipts_Hub_InventoryItem",
                        columns: x => new { x.ReliefHubId, x.InventoryItemId },
                        principalTable: "InventoryItems",
                        principalColumns: new[] { "ReliefHubId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryReceipts_ReliefHubs_ReliefHubId",
                        column: x => x.ReliefHubId,
                        principalTable: "ReliefHubs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryReceipts_Users_ReceivingActorUserId",
                        column: x => x.ReceivingActorUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryTransactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    InventoryItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(35,28)", precision: 35, scale: 28, nullable: false),
                    AvailableQuantityBefore = table.Column<decimal>(type: "numeric(57,28)", precision: 57, scale: 28, nullable: false),
                    ReservedQuantityBefore = table.Column<decimal>(type: "numeric(57,28)", precision: 57, scale: 28, nullable: false),
                    DistributedQuantityBefore = table.Column<decimal>(type: "numeric(57,28)", precision: 57, scale: 28, nullable: false),
                    AvailableQuantityAfter = table.Column<decimal>(type: "numeric(57,28)", precision: 57, scale: 28, nullable: false),
                    ReservedQuantityAfter = table.Column<decimal>(type: "numeric(57,28)", precision: 57, scale: 28, nullable: false),
                    DistributedQuantityAfter = table.Column<decimal>(type: "numeric(57,28)", precision: 57, scale: 28, nullable: false),
                    RelatedOperationReference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    TimestampUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryTransactions", x => x.Id);
                    table.CheckConstraint("CK_InventoryTransactions_QuantitiesNonnegative", "\"Quantity\" > 0 AND \"AvailableQuantityBefore\" >= 0 AND \"ReservedQuantityBefore\" >= 0 AND \"DistributedQuantityBefore\" >= 0 AND \"AvailableQuantityAfter\" >= 0 AND \"ReservedQuantityAfter\" >= 0 AND \"DistributedQuantityAfter\" >= 0");
                    table.CheckConstraint("CK_InventoryTransactions_Type", "\"Type\" BETWEEN 0 AND 6");
                    table.ForeignKey(
                        name: "FK_InventoryTransactions_InventoryItems_InventoryItemId",
                        column: x => x.InventoryItemId,
                        principalTable: "InventoryItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransactions_Users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryTransfers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceReliefHubId = table.Column<Guid>(type: "uuid", nullable: false),
                    DestinationReliefHubId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceInventoryItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    DestinationInventoryItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    TransferQuantity = table.Column<decimal>(type: "numeric(35,28)", precision: 35, scale: 28, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    InitiatingActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryTransfers", x => x.Id);
                    table.UniqueConstraint("AK_InventoryTransfers_Id_Hubs", x => new { x.Id, x.SourceReliefHubId, x.DestinationReliefHubId });
                    table.CheckConstraint("CK_InventoryTransfers_DifferentHubs", "\"SourceReliefHubId\" <> \"DestinationReliefHubId\"");
                    table.CheckConstraint("CK_InventoryTransfers_Quantity", "\"TransferQuantity\" > 0 AND \"TransferQuantity\" <= 1000000");
                    table.CheckConstraint("CK_InventoryTransfers_Status", "\"Status\" BETWEEN 0 AND 3");
                    table.CheckConstraint("CK_InventoryTransfers_Timestamps", "\"UpdatedAtUtc\" >= \"CreatedAtUtc\" AND (\"ReceivedAtUtc\" IS NULL OR \"ReceivedAtUtc\" >= \"CreatedAtUtc\")");
                    table.ForeignKey(
                        name: "FK_InventoryTransfers_DestinationHub",
                        column: x => x.DestinationReliefHubId,
                        principalTable: "ReliefHubs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransfers_DestinationHub_Item",
                        columns: x => new { x.DestinationReliefHubId, x.DestinationInventoryItemId },
                        principalTable: "InventoryItems",
                        principalColumns: new[] { "ReliefHubId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransfers_SourceHub",
                        column: x => x.SourceReliefHubId,
                        principalTable: "ReliefHubs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransfers_SourceHub_Item",
                        columns: x => new { x.SourceReliefHubId, x.SourceInventoryItemId },
                        principalTable: "InventoryItems",
                        principalColumns: new[] { "ReliefHubId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransfers_Users_InitiatingActorUserId",
                        column: x => x.InitiatingActorUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReliefDeliveries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RouteType = table.Column<int>(type: "integer", nullable: false),
                    DonationId = table.Column<Guid>(type: "uuid", nullable: true),
                    InventoryTransferId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReliefRequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceReliefHubId = table.Column<Guid>(type: "uuid", nullable: true),
                    DestinationReliefHubId = table.Column<Guid>(type: "uuid", nullable: true),
                    DestinationShelterId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    CreatedByActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PickedUpAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReliefDeliveries", x => x.Id);
                    table.CheckConstraint("CK_ReliefDeliveries_DifferentHubs", "\"SourceReliefHubId\" IS NULL OR \"DestinationReliefHubId\" IS NULL OR \"SourceReliefHubId\" <> \"DestinationReliefHubId\"");
                    table.CheckConstraint("CK_ReliefDeliveries_RouteType", "\"RouteType\" BETWEEN 0 AND 3");
                    table.CheckConstraint("CK_ReliefDeliveries_Status", "\"Status\" BETWEEN 0 AND 8");
                    table.CheckConstraint("CK_ReliefDeliveries_Timestamps", "\"UpdatedAtUtc\" >= \"CreatedAtUtc\" AND (\"PickedUpAtUtc\" IS NULL OR \"PickedUpAtUtc\" >= \"CreatedAtUtc\") AND (\"CompletedAtUtc\" IS NULL OR \"CompletedAtUtc\" >= \"CreatedAtUtc\")");
                    table.CheckConstraint("CK_ReliefDeliveries_TransferHubReferences", "\"InventoryTransferId\" IS NULL OR (\"SourceReliefHubId\" IS NOT NULL AND \"DestinationReliefHubId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_ReliefDeliveries_DestinationReliefHub",
                        column: x => x.DestinationReliefHubId,
                        principalTable: "ReliefHubs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReliefDeliveries_DestinationShelter",
                        column: x => x.DestinationShelterId,
                        principalTable: "Shelters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReliefDeliveries_Donations_DonationId",
                        column: x => x.DonationId,
                        principalTable: "Donations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReliefDeliveries_InventoryTransfer_Hubs",
                        columns: x => new { x.InventoryTransferId, x.SourceReliefHubId, x.DestinationReliefHubId },
                        principalTable: "InventoryTransfers",
                        principalColumns: new[] { "Id", "SourceReliefHubId", "DestinationReliefHubId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReliefDeliveries_ReliefRequests_ReliefRequestId",
                        column: x => x.ReliefRequestId,
                        principalTable: "ReliefRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReliefDeliveries_SourceReliefHub",
                        column: x => x.SourceReliefHubId,
                        principalTable: "ReliefHubs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReliefDeliveries_Users_CreatedByActorUserId",
                        column: x => x.CreatedByActorUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DeliveryAssignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DeliveryId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssignedActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorType = table.Column<int>(type: "integer", nullable: false),
                    AssignedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    AssignedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RespondedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RejectionReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryAssignments", x => x.Id);
                    table.CheckConstraint("CK_DeliveryAssignments_ActorType", "\"ActorType\" BETWEEN 0 AND 2");
                    table.CheckConstraint("CK_DeliveryAssignments_ResponseTime", "\"RespondedAtUtc\" IS NULL OR \"RespondedAtUtc\" >= \"AssignedAtUtc\"");
                    table.CheckConstraint("CK_DeliveryAssignments_Status", "\"Status\" BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_DeliveryAssignments_AssignedByUser",
                        column: x => x.AssignedByUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DeliveryAssignments_AssignedUser",
                        column: x => x.AssignedActorUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DeliveryAssignments_ReliefDeliveries_DeliveryId",
                        column: x => x.DeliveryId,
                        principalTable: "ReliefDeliveries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DeliveryItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DeliveryId = table.Column<Guid>(type: "uuid", nullable: false),
                    DonationItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    InventoryItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    InventoryAllocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Category = table.Column<int>(type: "integer", nullable: false),
                    UnitOfMeasurement = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    PlannedQuantity = table.Column<decimal>(type: "numeric(35,28)", precision: 35, scale: 28, nullable: false),
                    PickedUpQuantity = table.Column<decimal>(type: "numeric(35,28)", precision: 35, scale: 28, nullable: false),
                    ConfirmedReceivedQuantity = table.Column<decimal>(type: "numeric(35,28)", precision: 35, scale: 28, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryItems", x => x.Id);
                    table.UniqueConstraint("AK_DeliveryItems_DeliveryId_Id", x => new { x.DeliveryId, x.Id });
                    table.CheckConstraint("CK_DeliveryItems_AllocationItemTogether", "\"InventoryAllocationId\" IS NULL OR \"InventoryItemId\" IS NOT NULL");
                    table.CheckConstraint("CK_DeliveryItems_Category", "\"Category\" BETWEEN 0 AND 7");
                    table.CheckConstraint("CK_DeliveryItems_Quantities", "\"PlannedQuantity\" > 0 AND \"PlannedQuantity\" <= 1000000 AND \"PickedUpQuantity\" >= 0 AND \"PickedUpQuantity\" <= \"PlannedQuantity\" AND \"ConfirmedReceivedQuantity\" >= 0 AND \"ConfirmedReceivedQuantity\" <= \"PickedUpQuantity\"");
                    table.ForeignKey(
                        name: "FK_DeliveryItems_DonationItems_DonationItemId",
                        column: x => x.DonationItemId,
                        principalTable: "DonationItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DeliveryItems_InventoryAllocation_Item",
                        columns: x => new { x.InventoryAllocationId, x.InventoryItemId },
                        principalTable: "InventoryAllocations",
                        principalColumns: new[] { "Id", "InventoryItemId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DeliveryItems_InventoryItems_InventoryItemId",
                        column: x => x.InventoryItemId,
                        principalTable: "InventoryItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DeliveryItems_ReliefDeliveries_DeliveryId",
                        column: x => x.DeliveryId,
                        principalTable: "ReliefDeliveries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DeliveryStatusHistory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DeliveryId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreviousStatus = table.Column<int>(type: "integer", nullable: true),
                    NewStatus = table.Column<int>(type: "integer", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    TimestampUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryStatusHistory", x => x.Id);
                    table.CheckConstraint("CK_DeliveryStatusHistory_Statuses", "\"NewStatus\" BETWEEN 0 AND 8 AND (\"PreviousStatus\" IS NULL OR \"PreviousStatus\" BETWEEN 0 AND 8)");
                    table.ForeignKey(
                        name: "FK_DeliveryStatusHistory_ReliefDeliveries_DeliveryId",
                        column: x => x.DeliveryId,
                        principalTable: "ReliefDeliveries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DeliveryStatusHistory_Users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DeliveryConfirmations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DeliveryId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeliveryItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConfirmedReceivedQuantity = table.Column<decimal>(type: "numeric(35,28)", precision: 35, scale: 28, nullable: false),
                    MissingQuantity = table.Column<decimal>(type: "numeric(35,28)", precision: 35, scale: 28, nullable: false),
                    ConfirmingActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConfirmationOperationReference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ConfirmationOperationReferenceKey = table.Column<byte[]>(type: "bytea", nullable: false),
                    DiscrepancyNotes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ConfirmedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryConfirmations", x => x.Id);
                    table.CheckConstraint("CK_DeliveryConfirmations_Quantities", "\"ConfirmedReceivedQuantity\" >= 0 AND \"MissingQuantity\" >= 0 AND \"ConfirmedReceivedQuantity\" + \"MissingQuantity\" <= 1000000");
                    table.ForeignKey(
                        name: "FK_DeliveryConfirmations_DeliveryItems",
                        columns: x => new { x.DeliveryId, x.DeliveryItemId },
                        principalTable: "DeliveryItems",
                        principalColumns: new[] { "DeliveryId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DeliveryConfirmations_ReliefDeliveries_DeliveryId",
                        column: x => x.DeliveryId,
                        principalTable: "ReliefDeliveries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DeliveryConfirmations_Users_ConfirmingActorUserId",
                        column: x => x.ConfirmingActorUserId,
                        principalSchema: "public",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAssignments_AssignedActor_Status",
                table: "DeliveryAssignments",
                columns: new[] { "AssignedActorUserId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAssignments_AssignedByUserId",
                table: "DeliveryAssignments",
                column: "AssignedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAssignments_DeliveryId_AssignedAtUtc",
                table: "DeliveryAssignments",
                columns: new[] { "DeliveryId", "AssignedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "UX_DeliveryAssignments_OneActivePerDelivery",
                table: "DeliveryAssignments",
                column: "DeliveryId",
                unique: true,
                filter: "\"Status\" IN (0, 1)");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryConfirmations_ConfirmingActorUserId",
                table: "DeliveryConfirmations",
                column: "ConfirmingActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryConfirmations_DeliveryId_ConfirmedAtUtc",
                table: "DeliveryConfirmations",
                columns: new[] { "DeliveryId", "ConfirmedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryConfirmations_DeliveryId_DeliveryItemId",
                table: "DeliveryConfirmations",
                columns: new[] { "DeliveryId", "DeliveryItemId" });

            migrationBuilder.CreateIndex(
                name: "UX_DeliveryConfirmations_Delivery_Operation_Item",
                table: "DeliveryConfirmations",
                columns: new[] { "DeliveryId", "ConfirmationOperationReferenceKey", "DeliveryItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryItems_DeliveryId",
                table: "DeliveryItems",
                column: "DeliveryId");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryItems_DonationItemId",
                table: "DeliveryItems",
                column: "DonationItemId");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryItems_InventoryAllocationId",
                table: "DeliveryItems",
                column: "InventoryAllocationId");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryItems_InventoryAllocationId_InventoryItemId",
                table: "DeliveryItems",
                columns: new[] { "InventoryAllocationId", "InventoryItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryItems_InventoryItemId",
                table: "DeliveryItems",
                column: "InventoryItemId");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryStatusHistory_ActorUserId",
                table: "DeliveryStatusHistory",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryStatusHistory_DeliveryId_TimestampUtc",
                table: "DeliveryStatusHistory",
                columns: new[] { "DeliveryId", "TimestampUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DonationItems_DonationId",
                table: "DonationItems",
                column: "DonationId");

            migrationBuilder.CreateIndex(
                name: "IX_DonationItems_DonationId_Category",
                table: "DonationItems",
                columns: new[] { "DonationId", "Category" });

            migrationBuilder.CreateIndex(
                name: "IX_Donations_DonorUserId",
                table: "Donations",
                column: "DonorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Donations_DonorUserId_CreatedAtUtc",
                table: "Donations",
                columns: new[] { "DonorUserId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Donations_Status",
                table: "Donations",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_DonationStatusHistory_ActorUserId",
                table: "DonationStatusHistory",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_DonationStatusHistory_DonationId_TimestampUtc",
                table: "DonationStatusHistory",
                columns: new[] { "DonationId", "TimestampUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryAllocations_AllocatingActorUserId",
                table: "InventoryAllocations",
                column: "AllocatingActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryAllocations_InventoryItemId_Status",
                table: "InventoryAllocations",
                columns: new[] { "InventoryItemId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryAllocations_ReliefRequestId_Status",
                table: "InventoryAllocations",
                columns: new[] { "ReliefRequestId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_Hub_Category_Name_Unit",
                table: "InventoryItems",
                columns: new[] { "ReliefHubId", "Category", "Name", "UnitOfMeasurement" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_ReliefHubId",
                table: "InventoryItems",
                column: "ReliefHubId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryReceipts_Donation_Item",
                table: "InventoryReceipts",
                columns: new[] { "DonationId", "DonationItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryReceipts_ReceivingActorUserId",
                table: "InventoryReceipts",
                column: "ReceivingActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryReceipts_ReliefHubId",
                table: "InventoryReceipts",
                column: "ReliefHubId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryReceipts_ReliefHubId_InventoryItemId",
                table: "InventoryReceipts",
                columns: new[] { "ReliefHubId", "InventoryItemId" });

            migrationBuilder.CreateIndex(
                name: "UX_InventoryReceipts_OperationReferenceKey",
                table: "InventoryReceipts",
                column: "ReceiptOperationReferenceKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_ActorUserId",
                table: "InventoryTransactions",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_InventoryItemId_TimestampUtc",
                table: "InventoryTransactions",
                columns: new[] { "InventoryItemId", "TimestampUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_RelatedOperationReference",
                table: "InventoryTransactions",
                column: "RelatedOperationReference");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransfers_DestinationHub_Status",
                table: "InventoryTransfers",
                columns: new[] { "DestinationReliefHubId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransfers_DestinationReliefHubId_DestinationInvent~",
                table: "InventoryTransfers",
                columns: new[] { "DestinationReliefHubId", "DestinationInventoryItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransfers_InitiatingActorUserId",
                table: "InventoryTransfers",
                column: "InitiatingActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransfers_SourceHub_Status",
                table: "InventoryTransfers",
                columns: new[] { "SourceReliefHubId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransfers_SourceReliefHubId_SourceInventoryItemId",
                table: "InventoryTransfers",
                columns: new[] { "SourceReliefHubId", "SourceInventoryItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReliefDeliveries_CreatedByActorUserId",
                table: "ReliefDeliveries",
                column: "CreatedByActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ReliefDeliveries_DestinationHub_Status",
                table: "ReliefDeliveries",
                columns: new[] { "DestinationReliefHubId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ReliefDeliveries_DestinationShelter_Status",
                table: "ReliefDeliveries",
                columns: new[] { "DestinationShelterId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ReliefDeliveries_DonationId",
                table: "ReliefDeliveries",
                column: "DonationId");

            migrationBuilder.CreateIndex(
                name: "IX_ReliefDeliveries_InventoryTransferId",
                table: "ReliefDeliveries",
                column: "InventoryTransferId");

            migrationBuilder.CreateIndex(
                name: "IX_ReliefDeliveries_InventoryTransferId_SourceReliefHubId_Dest~",
                table: "ReliefDeliveries",
                columns: new[] { "InventoryTransferId", "SourceReliefHubId", "DestinationReliefHubId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReliefDeliveries_ReliefRequestId",
                table: "ReliefDeliveries",
                column: "ReliefRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_ReliefDeliveries_SourceReliefHubId",
                table: "ReliefDeliveries",
                column: "SourceReliefHubId");

            migrationBuilder.CreateIndex(
                name: "IX_ReliefDeliveries_Status_CreatedAtUtc",
                table: "ReliefDeliveries",
                columns: new[] { "Status", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ReliefHubs_IsActive_District",
                table: "ReliefHubs",
                columns: new[] { "IsActive", "District" });

            migrationBuilder.CreateIndex(
                name: "IX_RequestScreeningFlags_RelatedRequestId",
                table: "RequestScreeningFlags",
                column: "RelatedRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_RequestScreeningFlags_Result_Type",
                table: "RequestScreeningFlags",
                columns: new[] { "ScreeningResultId", "Type" });

            migrationBuilder.CreateIndex(
                name: "IX_RequestScreeningResults_AnalyzedByActorUserId",
                table: "RequestScreeningResults",
                column: "AnalyzedByActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_RequestScreeningResults_PendingReview",
                table: "RequestScreeningResults",
                columns: new[] { "ReviewStatus", "Outcome", "AnalyzedAtUtc" },
                filter: "\"ReviewStatus\" = 1");

            migrationBuilder.CreateIndex(
                name: "IX_RequestScreeningResults_Request_Type_AnalyzedAtUtc",
                table: "RequestScreeningResults",
                columns: new[] { "RequestId", "RequestType", "AnalyzedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RequestScreeningReviews_Result_ReviewedAtUtc",
                table: "RequestScreeningReviews",
                columns: new[] { "ScreeningResultId", "ReviewedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RequestScreeningReviews_ReviewerUserId",
                table: "RequestScreeningReviews",
                column: "ReviewerUserId");

            // Follow the existing backend-owned RLS pattern, scoped to the new tables.
            migrationBuilder.Sql("""
                DO $rescuelink_access$
                DECLARE
                    table_name text;
                    table_oid oid;
                    grantee_name text;
                    client_role record;
                    reachable record;
                    privilege_name text;
                BEGIN
                    IF current_user <> 'postgres' OR NOT EXISTS (
                        SELECT 1 FROM pg_roles WHERE rolname = current_user AND rolbypassrls) THEN
                        RAISE EXCEPTION 'RescueLink migration requires the approved postgres owner with BYPASSRLS.';
                    END IF;

                    FOREACH table_name IN ARRAY ARRAY[
                        'Donations', 'DonationItems', 'DonationStatusHistory', 'ReliefHubs',
                        'InventoryItems', 'InventoryAllocations', 'InventoryReceipts',
                        'InventoryTransactions', 'InventoryTransfers', 'ReliefDeliveries',
                        'DeliveryAssignments', 'DeliveryItems', 'DeliveryStatusHistory',
                        'DeliveryConfirmations', 'RequestScreeningResults',
                        'RequestScreeningFlags', 'RequestScreeningReviews'
                    ] LOOP
                        table_oid := to_regclass(format('public.%I', table_name));
                        IF NOT EXISTS (SELECT 1 FROM pg_class
                            WHERE oid = table_oid AND relkind = 'r'
                                AND relowner = 'postgres'::regrole AND NOT relforcerowsecurity)
                            OR EXISTS (SELECT 1 FROM pg_policy WHERE polrelid = table_oid) THEN
                            RAISE EXCEPTION 'Unexpected ownership, FORCE RLS, or policy on public.%.', table_name;
                        END IF;

                        EXECUTE format('ALTER TABLE public.%I ENABLE ROW LEVEL SECURITY', table_name);
                        EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE public.%I FROM PUBLIC', table_name);
                        FOR grantee_name IN
                            SELECT DISTINCT pg_get_userbyid(acl.grantee)
                            FROM pg_class c
                            CROSS JOIN LATERAL aclexplode(COALESCE(c.relacl, acldefault('r', c.relowner))) acl
                            WHERE c.oid = table_oid AND acl.grantee <> 0
                                AND acl.grantee <> 'postgres'::regrole
                        LOOP
                            EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE public.%I FROM %I', table_name, grantee_name);
                        END LOOP;

                        -- Check direct, inherited and SET ROLE access, including column grants.
                        FOR client_role IN SELECT oid, rolname FROM pg_roles
                            WHERE rolname IN ('anon', 'authenticated', 'service_role', 'authenticator')
                        LOOP
                            FOR reachable IN SELECT oid FROM pg_roles
                                WHERE oid = client_role.oid
                                    OR pg_has_role(client_role.oid, oid, 'USAGE')
                                    OR pg_has_role(client_role.oid, oid, 'SET')
                            LOOP
                                FOREACH privilege_name IN ARRAY ARRAY[
                                    'SELECT', 'INSERT', 'UPDATE', 'DELETE', 'TRUNCATE',
                                    'REFERENCES', 'TRIGGER', 'MAINTAIN'
                                ] LOOP
                                    IF has_table_privilege(reachable.oid, table_oid, privilege_name) THEN
                                        RAISE EXCEPTION 'Client role % retains % on public.%.', client_role.rolname, privilege_name, table_name;
                                    END IF;
                                END LOOP;
                                FOREACH privilege_name IN ARRAY ARRAY['SELECT', 'INSERT', 'UPDATE', 'REFERENCES'] LOOP
                                    IF has_any_column_privilege(reachable.oid, table_oid, privilege_name) THEN
                                        RAISE EXCEPTION 'Client role % retains column % on public.%.', client_role.rolname, privilege_name, table_name;
                                    END IF;
                                END LOOP;
                            END LOOP;
                        END LOOP;

                        IF EXISTS (SELECT 1 FROM pg_attribute a
                            CROSS JOIN LATERAL aclexplode(a.attacl) acl
                            WHERE a.attrelid = table_oid AND a.attnum > 0
                                AND NOT a.attisdropped AND acl.grantee = 0) THEN
                            RAISE EXCEPTION 'PUBLIC retains column privileges on public.%.', table_name;
                        END IF;
                        IF NOT EXISTS (SELECT 1 FROM pg_class WHERE oid = table_oid AND relrowsecurity) THEN
                            RAISE EXCEPTION 'RLS verification failed for public.%.', table_name;
                        END IF;
                        FOREACH privilege_name IN ARRAY ARRAY['SELECT', 'INSERT', 'UPDATE', 'DELETE'] LOOP
                            IF NOT has_table_privilege('postgres', table_oid, privilege_name) THEN
                                RAISE EXCEPTION 'Backend lacks % on public.%.', privilege_name, table_name;
                            END IF;
                        END LOOP;
                    END LOOP;
                END
                $rescuelink_access$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(PublicSchemaGuard);

            migrationBuilder.DropTable(
                name: "DeliveryAssignments");

            migrationBuilder.DropTable(
                name: "DeliveryConfirmations");

            migrationBuilder.DropTable(
                name: "DeliveryStatusHistory");

            migrationBuilder.DropTable(
                name: "DonationStatusHistory");

            migrationBuilder.DropTable(
                name: "InventoryReceipts");

            migrationBuilder.DropTable(
                name: "InventoryTransactions");

            migrationBuilder.DropTable(
                name: "RequestScreeningFlags");

            migrationBuilder.DropTable(
                name: "RequestScreeningReviews");

            migrationBuilder.DropTable(
                name: "DeliveryItems");

            migrationBuilder.DropTable(
                name: "RequestScreeningResults");

            migrationBuilder.DropTable(
                name: "DonationItems");

            migrationBuilder.DropTable(
                name: "InventoryAllocations");

            migrationBuilder.DropTable(
                name: "ReliefDeliveries");

            migrationBuilder.DropTable(
                name: "Donations");

            migrationBuilder.DropTable(
                name: "InventoryTransfers");

            migrationBuilder.DropTable(
                name: "InventoryItems");

            migrationBuilder.DropTable(
                name: "ReliefHubs");
        }
    }
}
