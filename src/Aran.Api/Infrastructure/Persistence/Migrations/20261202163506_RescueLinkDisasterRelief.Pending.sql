START TRANSACTION;
CREATE TABLE "Disasters" (
    "Id" uuid NOT NULL,
    "TitleEnglish" character varying(200) NOT NULL,
    "TitleSinhala" character varying(200) NOT NULL,
    "TitleTamil" character varying(200) NOT NULL,
    "ContentEnglish" character varying(10000) NOT NULL,
    "ContentSinhala" character varying(10000) NOT NULL,
    "ContentTamil" character varying(10000) NOT NULL,
    "Category" character varying(100) NOT NULL,
    "SourceAttribution" character varying(500) NOT NULL,
    "VerificationStatus" integer NOT NULL,
    "PublicationStatus" integer NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "UpdatedAt" timestamp with time zone NOT NULL,
    "PublishedAt" timestamp with time zone,
    "ExpiresAt" timestamp with time zone,
    CONSTRAINT "PK_Disasters" PRIMARY KEY ("Id")
);

CREATE TABLE "ReliefRequests" (
    "Id" uuid NOT NULL,
    "OwnerId" character varying(200) NOT NULL,
    "AffectedPersonCount" integer NOT NULL,
    "Urgency" integer NOT NULL,
    "LocationDescription" character varying(1000) NOT NULL,
    "Latitude" double precision,
    "Longitude" double precision,
    "Status" integer NOT NULL,
    "AdminNotes" character varying(2000),
    "CreatedAt" timestamp with time zone NOT NULL,
    "UpdatedAt" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_ReliefRequests" PRIMARY KEY ("Id")
);

CREATE TABLE "Shelters" (
    "Id" uuid NOT NULL,
    "Name" character varying(200) NOT NULL,
    "Address" character varying(1000),
    "Latitude" double precision NOT NULL,
    "Longitude" double precision NOT NULL,
    "ContactName" character varying(100),
    "ContactPhone" character varying(30),
    "Capacity" integer NOT NULL,
    "AvailablePlaces" integer NOT NULL,
    "FacilitiesJson" text NOT NULL,
    "SourceAttribution" character varying(500) NOT NULL,
    "IsVerified" boolean NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "UpdatedAt" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_Shelters" PRIMARY KEY ("Id"),
    CONSTRAINT "CK_Shelter_Capacity" CHECK ("AvailablePlaces" <= "Capacity")
);

CREATE TABLE "PreparednessGuidance" (
    "Id" uuid NOT NULL,
    "DisasterInformationId" uuid NOT NULL,
    "TitleEnglish" character varying(200) NOT NULL,
    "TitleSinhala" character varying(200) NOT NULL,
    "TitleTamil" character varying(200) NOT NULL,
    "ContentEnglish" character varying(10000) NOT NULL,
    "ContentSinhala" character varying(10000) NOT NULL,
    "ContentTamil" character varying(10000) NOT NULL,
    "Category" character varying(100) NOT NULL,
    "SourceAttribution" character varying(500) NOT NULL,
    "VerificationStatus" integer NOT NULL,
    "PublicationStatus" integer NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "UpdatedAt" timestamp with time zone NOT NULL,
    "PublishedAt" timestamp with time zone,
    "ExpiresAt" timestamp with time zone,
    CONSTRAINT "PK_PreparednessGuidance" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_PreparednessGuidance_Disasters_DisasterInformationId" FOREIGN KEY ("DisasterInformationId") REFERENCES "Disasters" ("Id") ON DELETE CASCADE
);

CREATE TABLE "ReliefRequestItems" (
    "Id" uuid NOT NULL,
    "ReliefRequestId" uuid NOT NULL,
    "Category" character varying(100) NOT NULL,
    "ItemName" character varying(200) NOT NULL,
    "Unit" character varying(30) NOT NULL,
    "Quantity" numeric(12,2) NOT NULL,
    CONSTRAINT "PK_ReliefRequestItems" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_ReliefRequestItems_ReliefRequests_ReliefRequestId" FOREIGN KEY ("ReliefRequestId") REFERENCES "ReliefRequests" ("Id") ON DELETE CASCADE
);

CREATE TABLE "ReliefRequestStatusHistory" (
    "Id" uuid NOT NULL,
    "ReliefRequestId" uuid NOT NULL,
    "PreviousStatus" integer,
    "NewStatus" integer NOT NULL,
    "ChangedBy" character varying(200) NOT NULL,
    "Note" character varying(1000),
    "ChangedAt" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_ReliefRequestStatusHistory" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_ReliefRequestStatusHistory_ReliefRequests_ReliefRequestId" FOREIGN KEY ("ReliefRequestId") REFERENCES "ReliefRequests" ("Id") ON DELETE CASCADE
);

CREATE TABLE "EvacuationGuidance" (
    "Id" uuid NOT NULL,
    "ShelterId" uuid NOT NULL,
    "ContentEnglish" character varying(5000) NOT NULL,
    "ContentSinhala" character varying(5000) NOT NULL,
    "ContentTamil" character varying(5000) NOT NULL,
    "SourceAttribution" character varying(500) NOT NULL,
    "IsVerified" boolean NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "UpdatedAt" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_EvacuationGuidance" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_EvacuationGuidance_Shelters_ShelterId" FOREIGN KEY ("ShelterId") REFERENCES "Shelters" ("Id") ON DELETE CASCADE
);

CREATE INDEX "IX_Disasters_PublicationStatus_VerificationStatus_ExpiresAt" ON "Disasters" ("PublicationStatus", "VerificationStatus", "ExpiresAt");

CREATE UNIQUE INDEX "IX_EvacuationGuidance_ShelterId" ON "EvacuationGuidance" ("ShelterId");

CREATE INDEX "IX_PreparednessGuidance_DisasterInformationId" ON "PreparednessGuidance" ("DisasterInformationId");

CREATE INDEX "IX_ReliefRequestItems_ReliefRequestId" ON "ReliefRequestItems" ("ReliefRequestId");

CREATE INDEX "IX_ReliefRequests_OwnerId_CreatedAt" ON "ReliefRequests" ("OwnerId", "CreatedAt");

CREATE INDEX "IX_ReliefRequests_Status_Urgency_CreatedAt" ON "ReliefRequests" ("Status", "Urgency", "CreatedAt");

CREATE INDEX "IX_ReliefRequestStatusHistory_ReliefRequestId_ChangedAt" ON "ReliefRequestStatusHistory" ("ReliefRequestId", "ChangedAt");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261202163506_RescueLinkDisasterRelief', '10.0.15');

COMMIT;

