using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNearFixProviderSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "provider_schedules",
                schema: "nearfix",
                columns: table => new
                {
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    working_days_mask = table.Column<int>(type: "integer", nullable: false),
                    start_time = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    end_time = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    time_zone = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    vacation_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    vacation_start = table.Column<DateOnly>(type: "date", nullable: true),
                    vacation_end = table.Column<DateOnly>(type: "date", nullable: true),
                    emergency_pause = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_provider_schedules", x => x.provider_id);
                    table.CheckConstraint("ck_schedule_days", "working_days_mask BETWEEN 1 AND 127");
                    table.CheckConstraint("ck_schedule_hours", "start_time < end_time");
                    table.CheckConstraint("ck_schedule_vacation", "(vacation_start IS NULL AND vacation_end IS NULL) OR (vacation_start IS NOT NULL AND vacation_end IS NOT NULL AND vacation_start <= vacation_end)");
                    table.CheckConstraint("ck_schedule_version", "version > 0");
                    table.ForeignKey(
                        name: "FK_provider_schedules_providers_provider_id",
                        column: x => x.provider_id,
                        principalSchema: "nearfix",
                        principalTable: "providers",
                        principalColumn: "provider_id",
                        onDelete: ReferentialAction.Restrict);
                });
            // Schedule data is backend-only, following the provider lifecycle ACL policy.
            migrationBuilder.Sql("""
                DO $access$
                DECLARE object_id oid; grantee_name text; client_name text; reachable record; privilege_name text;
                BEGIN
                    object_id := to_regclass('nearfix.provider_schedules');
                    ALTER TABLE nearfix.provider_schedules ENABLE ROW LEVEL SECURITY;
                    REVOKE ALL PRIVILEGES ON TABLE nearfix.provider_schedules FROM PUBLIC;
                    FOR grantee_name IN SELECT DISTINCT r.rolname FROM pg_class c
                        CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
                        WHERE c.oid=object_id AND r.rolname <> 'postgres' LOOP
                        EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE nearfix.provider_schedules FROM %I', grantee_name);
                    END LOOP;
                    IF NOT EXISTS (SELECT 1 FROM pg_class c JOIN pg_roles r ON r.oid=c.relowner
                        WHERE c.oid=object_id AND r.rolname='postgres' AND c.relrowsecurity AND NOT c.relforcerowsecurity)
                        OR EXISTS (SELECT 1 FROM pg_policy WHERE polrelid=object_id) THEN
                        RAISE EXCEPTION 'Unexpected ownership or RLS state on nearfix.provider_schedules';
                    END IF;
                    FOREACH client_name IN ARRAY ARRAY['anon','authenticated','service_role','authenticator'] LOOP
                        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname=client_name) THEN
                            FOR reachable IN SELECT oid FROM pg_roles WHERE rolname=client_name
                                OR pg_has_role(client_name, oid, 'USAGE') OR pg_has_role(client_name, oid, 'SET') LOOP
                                FOREACH privilege_name IN ARRAY ARRAY['SELECT','INSERT','UPDATE','DELETE','TRUNCATE','REFERENCES','TRIGGER','MAINTAIN'] LOOP
                                    IF has_table_privilege(reachable.oid, object_id, privilege_name) THEN
                                        RAISE EXCEPTION 'Unexpected client table access on nearfix.provider_schedules';
                                    END IF;
                                END LOOP;
                                FOREACH privilege_name IN ARRAY ARRAY['SELECT','INSERT','UPDATE','REFERENCES'] LOOP
                                    IF has_any_column_privilege(reachable.oid, object_id, privilege_name) THEN
                                        RAISE EXCEPTION 'Unexpected client column access on nearfix.provider_schedules';
                                    END IF;
                                END LOOP;
                            END LOOP;
                        END IF;
                    END LOOP;
                END $access$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "provider_schedules",
                schema: "nearfix");
        }
    }
}
