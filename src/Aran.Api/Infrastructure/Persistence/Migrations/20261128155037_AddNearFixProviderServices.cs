using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixProviderServices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $preflight$
                BEGIN
                    IF current_user <> 'postgres' OR NOT EXISTS (
                        SELECT 1 FROM pg_roles WHERE rolname = current_user AND rolbypassrls) THEN
                        RAISE EXCEPTION 'Provider Services requires the existing postgres backend owner with BYPASSRLS.';
                    END IF;
                    IF NOT EXISTS (SELECT 1 FROM public."__EFMigrationsHistory"
                        WHERE "MigrationId" = '20261127233441_AddCommonBackendWithSecurity') THEN
                        RAISE EXCEPTION 'Reconcile and deploy predecessor migrations before Provider Services.';
                    END IF;
                END $preflight$;
                """);
            migrationBuilder.CreateTable(
                name: "services",
                schema: "nearfix",
                columns: table => new
                {
                    service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_services", x => x.service_id);
                    table.CheckConstraint("ck_services_description", "description IS NULL OR length(description) <= 2000");
                    table.CheckConstraint("ck_services_name", "length(trim(name)) BETWEEN 1 AND 150");
                    table.CheckConstraint("ck_services_timestamps", "updated_at >= created_at");
                    table.ForeignKey(
                        name: "fk_services_category",
                        column: x => x.category_id,
                        principalSchema: "nearfix",
                        principalTable: "service_categories",
                        principalColumn: "category_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "provider_services",
                schema: "nearfix",
                columns: table => new
                {
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_provider_services", x => new { x.provider_id, x.service_id });
                    table.CheckConstraint("ck_provider_services_timestamps", "updated_at >= created_at");
                    table.ForeignKey(
                        name: "fk_provider_services_provider",
                        column: x => x.provider_id,
                        principalSchema: "nearfix",
                        principalTable: "providers",
                        principalColumn: "provider_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_provider_services_service",
                        column: x => x.service_id,
                        principalSchema: "nearfix",
                        principalTable: "services",
                        principalColumn: "service_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_provider_services_provider",
                schema: "nearfix",
                table: "provider_services",
                columns: new[] { "provider_id", "is_active" });

            migrationBuilder.CreateIndex(
                name: "ix_provider_services_service",
                schema: "nearfix",
                table: "provider_services",
                columns: new[] { "service_id", "is_active" });

            migrationBuilder.CreateIndex(
                name: "ix_services_category_listing",
                schema: "nearfix",
                table: "services",
                columns: new[] { "category_id", "is_active", "name", "service_id" });

            migrationBuilder.CreateIndex(
                name: "ix_services_listing",
                schema: "nearfix",
                table: "services",
                columns: new[] { "is_active", "name", "service_id" });

            // The API performs trusted identity checks; direct Supabase clients must not
            // bypass them. Limit security changes to these two newly created tables.
            migrationBuilder.Sql("""
                DO $access$
                DECLARE
                    target text;
                    object_id oid;
                    grantee_name text;
                    client_name text;
                    reachable record;
                    privilege_name text;
                BEGIN
                    FOREACH target IN ARRAY ARRAY['services', 'provider_services'] LOOP
                        object_id := to_regclass(format('nearfix.%I', target));
                        EXECUTE format('ALTER TABLE nearfix.%I ENABLE ROW LEVEL SECURITY', target);
                        EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE nearfix.%I FROM PUBLIC', target);
                        FOR grantee_name IN
                            SELECT DISTINCT r.rolname FROM pg_class c
                            CROSS JOIN LATERAL aclexplode(c.relacl) a
                            JOIN pg_roles r ON r.oid = a.grantee
                            WHERE c.oid = object_id AND r.rolname <> 'postgres'
                        LOOP
                            EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE nearfix.%I FROM %I', target, grantee_name);
                        END LOOP;
                        IF NOT EXISTS (SELECT 1 FROM pg_class c JOIN pg_roles r ON r.oid=c.relowner
                            WHERE c.oid=object_id AND r.rolname='postgres' AND c.relrowsecurity AND NOT c.relforcerowsecurity)
                            OR EXISTS (SELECT 1 FROM pg_policy WHERE polrelid=object_id) THEN
                            RAISE EXCEPTION 'Unexpected ownership or RLS state on nearfix.%', target;
                        END IF;
                        FOREACH client_name IN ARRAY ARRAY['anon','authenticated','service_role','authenticator'] LOOP
                            IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname=client_name) THEN
                                FOR reachable IN SELECT oid, rolname FROM pg_roles
                                    WHERE rolname=client_name OR pg_has_role(client_name, oid, 'USAGE')
                                        OR pg_has_role(client_name, oid, 'SET')
                                LOOP
                                    FOREACH privilege_name IN ARRAY ARRAY['SELECT','INSERT','UPDATE','DELETE','TRUNCATE','REFERENCES','TRIGGER','MAINTAIN'] LOOP
                                        IF has_table_privilege(reachable.oid, object_id, privilege_name) THEN
                                            RAISE EXCEPTION 'Unexpected client table access on nearfix.%', target;
                                        END IF;
                                    END LOOP;
                                    FOREACH privilege_name IN ARRAY ARRAY['SELECT','INSERT','UPDATE','REFERENCES'] LOOP
                                        IF has_any_column_privilege(reachable.oid, object_id, privilege_name) THEN
                                            RAISE EXCEPTION 'Unexpected client column access on nearfix.%', target;
                                        END IF;
                                    END LOOP;
                                END LOOP;
                            END IF;
                        END LOOP;
                    END LOOP;
                END $access$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "provider_services",
                schema: "nearfix");

            migrationBuilder.DropTable(
                name: "services",
                schema: "nearfix");
        }
    }
}
