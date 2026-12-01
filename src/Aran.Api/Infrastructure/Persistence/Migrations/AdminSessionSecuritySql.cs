namespace Aran.Api.Infrastructure.Persistence.Migrations;

internal static class AdminSessionSecuritySql
{
    internal static string SecureSessions => Secure("admin_sessions");
    internal static string SecureRefreshTokens => Secure("admin_session_refresh_tokens");

    private static string Secure(string tableName) => Script.Replace("__TABLE__", tableName, StringComparison.Ordinal);

    private const string Script = """
        DO $admin_session_security$
        DECLARE
            table_oid oid;
            grantee_name text;
            client_role record;
            privilege_name text;
        BEGIN
            table_oid := to_regclass('public.__TABLE__');
            IF table_oid IS NULL OR NOT EXISTS (
                SELECT 1 FROM pg_class
                WHERE oid = table_oid AND relkind = 'r'
                    AND relowner = 'postgres'::regrole AND NOT relforcerowsecurity)
                OR EXISTS (SELECT 1 FROM pg_policy WHERE polrelid = table_oid) THEN
                RAISE EXCEPTION 'Unexpected ownership or policy state on public.__TABLE__; review deployment hooks.';
            END IF;
            IF current_user <> 'postgres' OR NOT EXISTS (
                SELECT 1 FROM pg_roles WHERE rolname = current_user AND rolbypassrls) THEN
                RAISE EXCEPTION 'Admin session security requires the existing postgres backend owner with BYPASSRLS.';
            END IF;

            ALTER TABLE public.__TABLE__ ENABLE ROW LEVEL SECURITY;
            REVOKE ALL PRIVILEGES ON TABLE public.__TABLE__ FROM PUBLIC;
            FOR grantee_name IN
                SELECT DISTINCT pg_get_userbyid(acl.grantee)
                FROM pg_class c
                CROSS JOIN LATERAL aclexplode(COALESCE(c.relacl, acldefault('r', c.relowner))) acl
                WHERE c.oid = table_oid AND acl.grantee <> 0
                    AND acl.grantee <> 'postgres'::regrole
            LOOP
                EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE public.__TABLE__ FROM %I', grantee_name);
            END LOOP;

            FOR client_role IN SELECT oid, rolname FROM pg_roles
                WHERE rolname IN ('anon', 'authenticated', 'service_role', 'authenticator')
            LOOP
                IF EXISTS (SELECT 1 FROM pg_roles reachable
                    WHERE (reachable.oid = client_role.oid
                        OR pg_has_role(client_role.oid, reachable.oid, 'USAGE')
                        OR pg_has_role(client_role.oid, reachable.oid, 'SET'))
                    AND (has_table_privilege(reachable.oid, table_oid,
                            'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER')
                        OR has_any_column_privilege(reachable.oid, table_oid,
                            'SELECT, INSERT, UPDATE, REFERENCES'))) THEN
                    RAISE EXCEPTION 'Untrusted role % retains access to public.__TABLE__.', client_role.rolname;
                END IF;
            END LOOP;

            IF NOT EXISTS (SELECT 1 FROM pg_class WHERE oid = table_oid AND relrowsecurity) THEN
                RAISE EXCEPTION 'Backend access or RLS verification failed for public.__TABLE__.';
            END IF;
            FOREACH privilege_name IN ARRAY ARRAY['SELECT', 'INSERT', 'UPDATE', 'DELETE'] LOOP
                IF NOT has_table_privilege('postgres', table_oid, privilege_name) THEN
                    RAISE EXCEPTION 'Backend lacks % on public.__TABLE__.', privilege_name;
                END IF;
            END LOOP;
        END
        $admin_session_security$;
        """;
}
