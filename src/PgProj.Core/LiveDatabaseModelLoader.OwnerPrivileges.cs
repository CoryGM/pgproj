using Npgsql;
using NpgsqlTypes;
using PgProj.Semantics;

namespace PgProj.Core;

public sealed partial class LiveDatabaseModelLoader
{
    /// <summary>
    /// Sets <see cref="DatabaseModel.OwnerPrivileges"/> (G-448): what the owners among the roles the project grants to hold on their own objects. The other reads leave
    /// an owner's own entries out, since a project does not state them and must never revoke them; a project that does grant to an owner has them compared with this.
    /// A list that is null is PostgreSQL's default, every privilege; one written out can lack some, when they were revoked from the owner. Nothing is read when the
    /// project grants nothing to a role.
    /// </summary>
    public async Task ReadOwnerPrivilegesAsync(NpgsqlConnection connection, DatabaseModel projectModel, DatabaseModel liveModel, IReadOnlyList<string> scopeSchemas, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(projectModel);
        ArgumentNullException.ThrowIfNull(liveModel);
        ArgumentNullException.ThrowIfNull(scopeSchemas);

        var grantees = projectModel.Grants.Values
            .Where(static grant => !grant.RevokesDefault && grant.Grantee is not null && grant.ObjectKey?.StartsWith("role:", StringComparison.Ordinal) == false)
            .Select(static grant => grant.Grantee!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (grantees.Length == 0)
        {
            return;
        }

        // Each row is the GRANT that says what the owner holds, so it is read by the parser into the same form as the project's.
        const string ownerPrivilegeSql =
            """
            with roles as (select oid, rolname from pg_catalog.pg_roles where rolname = any(@grantees)),
            held as (
                select format('SCHEMA %I', ns.nspname) as target, ns.nspname as schema_name, ns.nspowner as owner, coalesce(ns.nspacl, pg_catalog.acldefault('n', ns.nspowner)) as acl
                from pg_catalog.pg_namespace ns
                union all
                select format('%s %I.%I', case when cls.relkind = 'S' then 'SEQUENCE' else 'TABLE' end, ns.nspname, cls.relname), ns.nspname, cls.relowner,
                       coalesce(cls.relacl, pg_catalog.acldefault(case when cls.relkind = 'S' then 's'::"char" else 'r'::"char" end, cls.relowner))
                from pg_catalog.pg_class cls
                inner join pg_catalog.pg_namespace ns on ns.oid = cls.relnamespace
                where cls.relkind in ('r', 'p', 'v', 'm', 'f', 'S')
                union all
                select format('%s %I.%I(%s)', case when proc.prokind = 'p' then 'PROCEDURE' else 'FUNCTION' end, ns.nspname, proc.proname, pg_catalog.oidvectortypes(proc.proargtypes)),
                       ns.nspname, proc.proowner, coalesce(proc.proacl, pg_catalog.acldefault('f', proc.proowner))
                from pg_catalog.pg_proc proc
                inner join pg_catalog.pg_namespace ns on ns.oid = proc.pronamespace
                union all
                select format('TYPE %I.%I', ns.nspname, typ.typname), ns.nspname, typ.typowner, coalesce(typ.typacl, pg_catalog.acldefault('T', typ.typowner))
                from pg_catalog.pg_type typ
                inner join pg_catalog.pg_namespace ns on ns.oid = typ.typnamespace
                where typ.typtype in ('e', 'r', 'd', 'c', 'b') and typ.typcategory <> 'A'
                  and (typ.typtype <> 'c' or exists (select 1 from pg_catalog.pg_class rc where rc.oid = typ.typrelid and rc.relkind = 'c'))
                union all
                select format('FOREIGN DATA WRAPPER %I', w.fdwname), null, w.fdwowner, coalesce(w.fdwacl, pg_catalog.acldefault('F', w.fdwowner))
                from pg_catalog.pg_foreign_data_wrapper w
                union all
                select format('FOREIGN SERVER %I', s.srvname), null, s.srvowner, coalesce(s.srvacl, pg_catalog.acldefault('S', s.srvowner))
                from pg_catalog.pg_foreign_server s
            )
            select format('GRANT %s ON %s TO %I', string_agg(distinct acl.privilege_type, ', '), held.target, roles.rolname)
            from held
            inner join roles on roles.oid = held.owner
            cross join lateral pg_catalog.aclexplode(held.acl) acl
            where acl.grantee = held.owner
              and (held.schema_name is null or (held.schema_name not like 'pg\_%' and held.schema_name <> 'information_schema'))
              and (@schemas is null or held.schema_name is null or held.schema_name = any(@schemas))
            group by held.target, roles.rolname
            union all
            -- A column's list holds only what was granted on the column.
            select format('GRANT %s (%I) ON TABLE %I.%I TO %I', acl.privilege_type, att.attname, ns.nspname, cls.relname, roles.rolname)
            from pg_catalog.pg_attribute att
            inner join pg_catalog.pg_class cls on cls.oid = att.attrelid
            inner join pg_catalog.pg_namespace ns on ns.oid = cls.relnamespace
            inner join roles on roles.oid = cls.relowner
            cross join lateral pg_catalog.aclexplode(att.attacl) acl
            where att.attacl is not null and att.attnum > 0 and not att.attisdropped
              and cls.relkind in ('r', 'p', 'v', 'm', 'f')
              and acl.grantee = cls.relowner
              and ns.nspname not like 'pg\_%' and ns.nspname <> 'information_schema'
              and (@schemas is null or ns.nspname = any(@schemas))
            union all
            -- A role's own entry in its default privileges: with no IN SCHEMA, PostgreSQL stores no list while it is the built-in one; in a schema, only what was granted.
            select format('ALTER DEFAULT PRIVILEGES FOR ROLE %I%s GRANT %s ON %s TO %I', rules.rolname, coalesce(' IN SCHEMA ' || pg_catalog.quote_ident(rules.nspname), ''),
                          string_agg(distinct acl.privilege_type, ', '), rules.kind, rules.rolname)
            from (
                select roles.oid, roles.rolname, null::name as nspname, kinds.kind, coalesce(stored.defaclacl, pg_catalog.acldefault(kinds.builtin, roles.oid)) as acl
                from roles
                cross join (values ('r'::"char", 'r'::"char", 'TABLES'), ('S', 's', 'SEQUENCES'), ('f', 'f', 'FUNCTIONS'), ('T', 'T', 'TYPES'), ('n', 'n', 'SCHEMAS')) as kinds (code, builtin, kind)
                left join pg_catalog.pg_default_acl stored on stored.defaclrole = roles.oid and stored.defaclnamespace = 0 and stored.defaclobjtype = kinds.code
                union all
                select roles.oid, roles.rolname, ns.nspname, case stored.defaclobjtype when 'r' then 'TABLES' when 'S' then 'SEQUENCES' when 'f' then 'FUNCTIONS' else 'TYPES' end, stored.defaclacl
                from pg_catalog.pg_default_acl stored
                inner join roles on roles.oid = stored.defaclrole
                inner join pg_catalog.pg_namespace ns on ns.oid = stored.defaclnamespace
                where stored.defaclobjtype in ('r', 'S', 'f', 'T')
            ) rules
            cross join lateral pg_catalog.aclexplode(rules.acl) acl
            where acl.grantee = rules.oid
            group by rules.rolname, rules.nspname, rules.kind;
            """;

        var statements = await ReadPinnedAsync(
            connection,
            async () =>
            {
                var rows = new List<string>();
                await using var command = CreateCommand(ownerPrivilegeSql, connection, scopeSchemas);
                command.Parameters.Add(new NpgsqlParameter("grantees", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = grantees });
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    rows.Add(reader.GetString(0));
                }

                return rows;
            },
            cancellationToken);
        if (statements.Count == 0)
        {
            return;
        }

        var held = BuildModelFromSnapshotSql(string.Join(";\n", statements) + ";", excludeOwners: true);

        // An owner can always grant its own privileges on, so WITH GRANT OPTION gives it nothing more.
        liveModel.OwnerPrivileges = held.Grants.Values
            .SelectMany(grant => GrantExpansion.Expand(grant, held, liveModel.ConnectedRole))
            .SelectMany(static atom => new[] { atom with { WithGrantOption = false }, atom with { WithGrantOption = true } })
            .ToHashSet();
    }
}
