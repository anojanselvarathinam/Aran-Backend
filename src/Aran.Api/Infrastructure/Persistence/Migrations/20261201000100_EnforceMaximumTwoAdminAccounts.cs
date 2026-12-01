using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations;

public partial class EnforceMaximumTwoAdminAccounts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION public.enforce_maximum_two_admin_accounts()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                admin_role_id uuid;
                assigned_accounts integer;
            BEGIN
                SELECT role_id INTO admin_role_id
                FROM public.roles
                WHERE role_code = 'admin' AND scope = 'shared'
                FOR UPDATE;

                IF NEW.role_id = admin_role_id THEN
                    SELECT count(*) INTO assigned_accounts
                    FROM public.user_roles
                    WHERE role_id = admin_role_id AND user_id <> NEW.user_id;

                    IF assigned_accounts >= 2 THEN
                        RAISE EXCEPTION 'Maximum Admin account limit reached. Only two Admin accounts are permitted.'
                            USING ERRCODE = '23514', CONSTRAINT = 'ck_user_roles_maximum_two_admins';
                    END IF;
                END IF;
                RETURN NEW;
            END;
            $$;

            CREATE TRIGGER trg_user_roles_maximum_two_admins
            BEFORE INSERT OR UPDATE OF user_id, role_id ON public.user_roles
            FOR EACH ROW EXECUTE FUNCTION public.enforce_maximum_two_admin_accounts();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS trg_user_roles_maximum_two_admins ON public.user_roles;
            DROP FUNCTION IF EXISTS public.enforce_maximum_two_admin_accounts();
            """);
    }
}
