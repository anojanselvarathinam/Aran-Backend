using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aran.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUserRolesRoleIdIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $index_migration$
                DECLARE
                    target_table oid;
                    index_relation oid;
                    index_table oid;
                    is_unique boolean;
                    is_valid boolean;
                    is_ready boolean;
                    is_live boolean;
                    key_attribute_count smallint;
                    total_attribute_count smallint;
                    index_expressions pg_node_tree;
                    index_predicate pg_node_tree;
                    access_method text;
                    key_definition text;
                    full_definition text;
                    key_attribute_number smallint;
                    role_id_attribute_number smallint;
                    key_options smallint;
                    default_operator_class boolean;
                    key_collation oid;
                BEGIN
                    target_table := to_regclass('public.user_roles');
                    IF target_table IS NULL THEN
                        RAISE EXCEPTION 'Cannot reconcile IX_user_roles_role_id: public.user_roles does not exist.';
                    END IF;

                    index_relation := to_regclass('public."IX_user_roles_role_id"');
                    IF index_relation IS NULL THEN
                        CREATE INDEX "IX_user_roles_role_id"
                            ON public.user_roles USING btree (role_id);
                    ELSE
                        SELECT
                            index_data.indrelid,
                            index_data.indisunique,
                            index_data.indisvalid,
                            index_data.indisready,
                            index_data.indislive,
                            index_data.indnkeyatts,
                            index_data.indnatts,
                            index_data.indexprs,
                            index_data.indpred,
                            access_method_data.amname,
                            pg_get_indexdef(index_data.indexrelid, 1, true),
                            pg_get_indexdef(index_data.indexrelid),
                            index_data.indkey[0],
                            index_data.indoption[0],
                            operator_class.opcdefault,
                            index_data.indcollation[0]
                        INTO
                            index_table,
                            is_unique,
                            is_valid,
                            is_ready,
                            is_live,
                            key_attribute_count,
                            total_attribute_count,
                            index_expressions,
                            index_predicate,
                            access_method,
                            key_definition,
                            full_definition,
                            key_attribute_number,
                            key_options,
                            default_operator_class,
                            key_collation
                        FROM pg_index AS index_data
                        JOIN pg_class AS index_class
                            ON index_class.oid = index_data.indexrelid
                        JOIN pg_am AS access_method_data
                            ON access_method_data.oid = index_class.relam
                        JOIN pg_opclass AS operator_class
                            ON operator_class.oid = index_data.indclass[0]
                        WHERE index_data.indexrelid = index_relation;

                        IF NOT FOUND THEN
                            RAISE EXCEPTION 'Cannot reconcile IX_user_roles_role_id: an object with that name exists but is not an index.';
                        END IF;

                        SELECT attribute.attnum
                        INTO role_id_attribute_number
                        FROM pg_attribute AS attribute
                        WHERE attribute.attrelid = target_table
                          AND attribute.attname = 'role_id'
                          AND NOT attribute.attisdropped;

                        IF index_table <> target_table
                            OR is_unique
                            OR NOT is_valid
                            OR NOT is_ready
                            OR NOT is_live
                            OR key_attribute_count <> 1
                            OR total_attribute_count <> 1
                            OR index_expressions IS NOT NULL
                            OR index_predicate IS NOT NULL
                            OR access_method <> 'btree'
                            OR key_definition <> 'role_id'
                            OR key_attribute_number <> role_id_attribute_number
                            OR key_options <> 0
                            OR NOT default_operator_class
                            OR key_collation <> 0
                            OR regexp_replace(full_definition, '\s+', ' ', 'g')
                                <> 'CREATE INDEX "IX_user_roles_role_id" ON public.user_roles USING btree (role_id)' THEN
                            RAISE EXCEPTION 'Cannot reconcile IX_user_roles_role_id: the existing index definition is incompatible.';
                        END IF;
                    END IF;
                END
                $index_migration$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The authentication baseline expects this index to remain present.
        }
    }
}
