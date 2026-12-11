using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddIdentityFacePhoto : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "face_content_type",
                schema: "public",
                table: "provider_identity_cases",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "face_sha256",
                schema: "public",
                table: "provider_identity_cases",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "face_storage_key",
                schema: "public",
                table: "provider_identity_cases",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "face_uploaded_at_utc",
                schema: "public",
                table: "provider_identity_cases",
                type: "timestamp with time zone",
                nullable: true);

            // Identity cases may now belong to a NearFix provider or a RescueLink volunteer application.
            migrationBuilder.Sql(OwnerGuard("""
                ((r.role_code = 'service_provider' AND r.scope = 'nearfix')
                    OR (r.role_code = 'volunteer' AND r.scope = 'rescuelink'))
                """, "Identity case must belong to its provider or volunteer application owner."));
        }

        private static string OwnerGuard(string roleCondition, string message) => $$"""
            CREATE OR REPLACE FUNCTION public.guard_provider_identity_owner() RETURNS trigger
            LANGUAGE plpgsql SECURITY INVOKER SET search_path = pg_catalog, pg_temp AS $$
            BEGIN
                IF TG_OP = 'UPDATE' THEN
                    IF ROW(NEW.application_id, NEW.user_id) IS DISTINCT FROM ROW(OLD.application_id, OLD.user_id) THEN
                        RAISE EXCEPTION 'Provider identity ownership is immutable.' USING ERRCODE = '23514';
                    END IF;
                END IF;
                IF NOT EXISTS (
                    SELECT 1 FROM public.role_applications a
                    JOIN public.roles r ON r.role_id = a.role_id
                    WHERE a.application_id = NEW.application_id AND a.user_id = NEW.user_id
                        AND {{roleCondition}}) THEN
                    RAISE EXCEPTION '{{message}}' USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END;
            $$;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(OwnerGuard("r.role_code = 'service_provider' AND r.scope = 'nearfix'",
                "Identity case must belong to its NearFix provider application owner."));

            migrationBuilder.DropColumn(
                name: "face_content_type",
                schema: "public",
                table: "provider_identity_cases");

            migrationBuilder.DropColumn(
                name: "face_sha256",
                schema: "public",
                table: "provider_identity_cases");

            migrationBuilder.DropColumn(
                name: "face_storage_key",
                schema: "public",
                table: "provider_identity_cases");

            migrationBuilder.DropColumn(
                name: "face_uploaded_at_utc",
                schema: "public",
                table: "provider_identity_cases");
        }
    }
}
