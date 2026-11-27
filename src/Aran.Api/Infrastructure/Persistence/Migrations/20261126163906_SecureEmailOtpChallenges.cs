using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SecureEmailOtpChallenges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $secure_email_otp$
                DECLARE
                    otp_table oid;
                    postgres_role oid;
                    table_owner oid;
                    postgres_is_superuser boolean;
                    postgres_bypasses_rls boolean;
                    table_forces_rls boolean;
                    table_has_rls boolean;
                    target_role text;
                    privilege_name text;
                BEGIN
                    otp_table := to_regclass('public.email_otp_challenges');
                    IF otp_table IS NULL THEN
                        RAISE EXCEPTION 'Cannot secure public.email_otp_challenges: table does not exist.';
                    END IF;

                    SELECT oid, rolsuper, rolbypassrls
                    INTO postgres_role, postgres_is_superuser, postgres_bypasses_rls
                    FROM pg_roles
                    WHERE rolname = 'postgres';

                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Cannot secure public.email_otp_challenges: expected backend role postgres does not exist.';
                    END IF;

                    SELECT relowner, relforcerowsecurity
                    INTO table_owner, table_forces_rls
                    FROM pg_class
                    WHERE oid = otp_table
                      AND relkind IN ('r', 'p');

                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Cannot secure public.email_otp_challenges: target is not a regular or partitioned table.';
                    END IF;

                    IF NOT postgres_is_superuser
                       AND NOT postgres_bypasses_rls
                       AND NOT (table_owner = postgres_role AND NOT table_forces_rls) THEN
                        RAISE EXCEPTION 'Cannot preserve backend access: postgres is neither an RLS-bypass role nor the non-FORCE table owner.';
                    END IF;

                    EXECUTE 'REVOKE ALL PRIVILEGES ON TABLE public.email_otp_challenges FROM PUBLIC';

                    FOR target_role IN
                        SELECT unnest(ARRAY['anon', 'authenticated', 'service_role']::text[])
                    LOOP
                        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = target_role) THEN
                            EXECUTE format(
                                'REVOKE ALL PRIVILEGES ON TABLE public.email_otp_challenges FROM %I',
                                target_role);
                        END IF;
                    END LOOP;

                    EXECUTE 'GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public.email_otp_challenges TO postgres';
                    EXECUTE 'ALTER TABLE public.email_otp_challenges ENABLE ROW LEVEL SECURITY';

                    SELECT relrowsecurity
                    INTO table_has_rls
                    FROM pg_class
                    WHERE oid = otp_table;

                    IF NOT table_has_rls THEN
                        RAISE EXCEPTION 'Cannot secure public.email_otp_challenges: row-level security was not enabled.';
                    END IF;

                    FOREACH privilege_name IN ARRAY ARRAY['SELECT', 'INSERT', 'UPDATE', 'DELETE']::text[]
                    LOOP
                        IF NOT has_table_privilege(postgres_role, otp_table, privilege_name) THEN
                            RAISE EXCEPTION 'Cannot preserve backend access: postgres lacks % on public.email_otp_challenges.', privilege_name;
                        END IF;
                    END LOOP;

                    FOR target_role IN
                        SELECT unnest(ARRAY['anon', 'authenticated', 'service_role']::text[])
                    LOOP
                        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = target_role) THEN
                            FOREACH privilege_name IN ARRAY ARRAY['SELECT', 'INSERT', 'UPDATE', 'DELETE', 'TRUNCATE', 'REFERENCES', 'TRIGGER']::text[]
                            LOOP
                                IF has_table_privilege(target_role, otp_table, privilege_name) THEN
                                    RAISE EXCEPTION 'Cannot secure public.email_otp_challenges: role % retains % privilege.', target_role, privilege_name;
                                END IF;
                            END LOOP;
                        END IF;
                    END LOOP;

                    IF EXISTS (
                        SELECT 1
                        FROM pg_class AS relation
                        CROSS JOIN LATERAL aclexplode(
                            COALESCE(relation.relacl, acldefault('r', relation.relowner))) AS acl_entry
                        WHERE relation.oid = otp_table
                          AND acl_entry.grantee = 0
                    ) THEN
                        RAISE EXCEPTION 'Cannot secure public.email_otp_challenges: PUBLIC retains table privileges.';
                    END IF;
                END
                $secure_email_otp$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException(
                "SecureEmailOtpChallenges cannot be rolled back automatically because doing so could restore insecure access.");
        }
    }
}
