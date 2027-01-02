using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using CronusFlow.Data;

namespace CronusFlow.Data.SqlServer;

public static partial class CronusFlowSqlServerSchemaValidator
{
    private static async Task<CronusFlowSchemaValidation> ValidateRolePermissionsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CronusFlowSqlServerSchemaDefinition definition,
        CancellationToken cancellationToken)
    {
        var ownerRole = CronusFlowSqlServerSchemaObjects.OwnerRoleName;
        var tenantRole = CronusFlowSqlServerSchemaObjects.TenantRoleName;
        var platformRole = CronusFlowSqlServerSchemaObjects.PlatformRoleName;
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var command = CreateCommand(
            connection, transaction,
            """
            SELECT name FROM sys.database_principals
            WHERE type = N'R' AND name IN (@ownerRole, @tenantRole, @platformRole);
            """,
            ("@ownerRole", ownerRole), ("@tenantRole", tenantRole), ("@platformRole", platformRole)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                roles.Add(reader.GetString(0));
            }
        }

        var missingRoles = new[] { ownerRole, tenantRole, platformRole }
            .Where(role => !roles.Contains(role)).ToArray();
        if (missingRoles.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                $"Required SQL Server roles are missing: {string.Join(", ", missingRoles)}.");
        }

        await using (var command = CreateCommand(
            connection, transaction,
            """
            WITH role_chain AS
            (
                SELECT role_principal.name AS parent_role, member_principal.name AS member_role
                FROM sys.database_role_members AS membership
                JOIN sys.database_principals AS role_principal
                  ON role_principal.principal_id = membership.role_principal_id
                JOIN sys.database_principals AS member_principal
                  ON member_principal.principal_id = membership.member_principal_id
                UNION ALL
                SELECT chain.parent_role, child_member.name
                FROM role_chain AS chain
                JOIN sys.database_principals AS parent
                  ON parent.name = chain.member_role
                JOIN sys.database_role_members AS nested
                  ON nested.role_principal_id = parent.principal_id
                JOIN sys.database_principals AS child_member
                  ON child_member.principal_id = nested.member_principal_id
            )
            SELECT parent_role, member_role
            FROM role_chain
            WHERE member_role IN (@ownerRole, @tenantRole, @platformRole)
               OR parent_role IN (N'db_owner', N'db_securityadmin', N'db_accessadmin', N'db_ddladmin')
                  AND member_role IN (@tenantRole, @platformRole);
            """,
            ("@ownerRole", ownerRole), ("@tenantRole", tenantRole), ("@platformRole", platformRole)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return CronusFlowSchemaValidation.Fail(
                    $"SQL Server role '{reader.GetString(1)}' must remain separate and cannot be a member of '{reader.GetString(0)}'.");
            }
        }

        await using (var command = CreateCommand(
            connection, transaction,
            """
            SELECT COUNT(*)
            FROM sys.tables AS table_object
            JOIN sys.database_principals AS owner ON owner.principal_id = table_object.principal_id
            WHERE owner.name IN (@tenantRole, @platformRole);
            """,
            ("@tenantRole", tenantRole), ("@platformRole", platformRole)))
        {
            var ownedTables = Convert.ToInt32(
                await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                CultureInfo.InvariantCulture);
            if (ownedTables > 0)
            {
                return CronusFlowSchemaValidation.Fail(
                    "Runtime SQL Server roles must not own module schema tables.");
            }
        }

        var actual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var command = CreateCommand(
            connection, transaction,
            """
            SELECT grantee.name, permission.class, permission.minor_id,
                   CASE
                       WHEN permission.class = 0 THEN N''
                       WHEN permission.class = 3 THEN SCHEMA_NAME(permission.major_id)
                       WHEN permission.class = 1 THEN OBJECT_NAME(permission.major_id)
                       ELSE CONVERT(nvarchar(128), permission.major_id)
                   END,
                   permission.permission_name,
                   permission.state
            FROM sys.database_permissions AS permission
            JOIN sys.database_principals AS grantee
              ON grantee.principal_id = permission.grantee_principal_id
            WHERE grantee.name IN (@ownerRole, @tenantRole, @platformRole)
              AND permission.state IN (N'G', N'W', N'D');
            """,
            ("@ownerRole", ownerRole), ("@tenantRole", tenantRole), ("@platformRole", platformRole)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var grantee = reader.GetString(0);
                var permissionClass = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
                var minorId = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture);
                if (minorId != 0)
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"Unexpected column permission for SQL Server role '{grantee}'.");
                }

                var major = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
                var permissionName = reader.GetString(4);
                var state = reader.GetString(5).Trim().ToUpperInvariant();
                actual.Add($"{grantee}|{permissionClass}|{major}|{permissionName}|{state}");
            }
        }

        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tenantTables = CronusFlowSqlServerRoleProvisioning.GetTenantTables(model, definition);
        var platformTables = CronusFlowSqlServerRoleProvisioning.GetPlatformTables(model, definition);
        foreach (var table in tenantTables)
        {
            foreach (var permission in CronusFlowSqlServerRoleProvisioning.TenantTablePermissions)
            {
                expected.Add($"{tenantRole}|1|{table}|{permission}|G");
                expected.Add($"{platformRole}|1|{table}|{permission}|D");
            }
        }

        foreach (var table in platformTables)
        {
            foreach (var permission in CronusFlowSqlServerRoleProvisioning.TenantTablePermissions)
            {
                expected.Add($"{platformRole}|1|{table}|{permission}|G");
                expected.Add($"{tenantRole}|1|{table}|{permission}|D");
            }
        }

        foreach (var table in definition.TenantUnscopedTables)
        {
            foreach (var permission in CronusFlowSqlServerRoleProvisioning.TenantTablePermissions)
            {
                expected.Add($"{tenantRole}|1|{table}|{permission}|G");
                expected.Add($"{platformRole}|1|{table}|{permission}|D");
            }
        }

        foreach (var role in new[] { tenantRole, platformRole })
        {
            foreach (var table in definition.DeniedForRuntimeRoles)
            {
                foreach (var permission in CronusFlowSqlServerRoleProvisioning.TenantTablePermissions)
                {
                    expected.Add($"{role}|1|{table}|{permission}|D");
                }
            }

            foreach (var permission in CronusFlowSqlServerRoleProvisioning.DeniedDatabasePermissions)
            {
                expected.Add($"{role}|0||{permission}|D");
            }

            expected.Add($"{role}|3|dbo|ALTER|D");
        }

        foreach (var permission in CronusFlowSqlServerRoleProvisioning.OwnerGrantPermissions)
        {
            expected.Add($"{ownerRole}|0||{permission}|W");
        }

        expected.Add($"{ownerRole}|0||CONTROL|W");
        expected.Add($"{ownerRole}|3|dbo|CONTROL|W");

        var missing = expected.Except(actual, StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase).ToArray();
        var unexpected = actual.Except(expected, StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase).ToArray();
        if (missing.Length > 0 || unexpected.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                "The SQL Server role permission set does not match the required least-privilege grants "
                + $"(missing: {string.Join(", ", missing)}; unexpected: {string.Join(", ", unexpected)}).");
        }

        return CronusFlowSchemaValidation.Pass();
    }

    private static string PredicateKey(string table, string type, string operation)
    {
        var normalizedType = type.Trim().ToUpperInvariant();
        var normalizedOperation = normalizedType == "FILTER"
            ? string.Empty
            : operation.Trim().ToUpperInvariant();
        return $"{table}|{normalizedType}|{normalizedOperation}";
    }

    private static bool TenantPredicateEquals(string? definition)
    {
        if (string.IsNullOrWhiteSpace(definition))
        {
            return false;
        }

        var normalized = Regex.Replace(
            definition.Replace("[", string.Empty, StringComparison.Ordinal)
                .Replace("]", string.Empty, StringComparison.Ordinal),
            @"\s+",
            string.Empty);
        while (normalized.Length >= 2 && normalized[0] == '(' && normalized[^1] == ')')
        {
            normalized = normalized[1..^1];
        }

        var expected =
            $"dbo.{CronusFlowSqlServerSchemaObjects.PredicateFunctionName}(organization_id)";
        return string.Equals(normalized, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SqlEquals(string? actual, string expected) =>
        CronusFlowSqlServerSqlExpression.AreEquivalent(actual, expected);

    private static string NormalizeType(string type) =>
        Regex.Replace(type, @"\s+", string.Empty).ToLowerInvariant();

    private static string FormatType(string name, short maxLength, byte precision, byte scale)
    {
        var lower = name.ToLowerInvariant();
        if (lower is "nvarchar" or "nchar")
        {
            return maxLength == -1 ? $"{lower}(max)" : $"{lower}({maxLength / 2})";
        }

        if (lower is "varchar" or "char" or "varbinary" or "binary")
        {
            return maxLength == -1 ? $"{lower}(max)" : $"{lower}({maxLength})";
        }

        if (lower is "decimal" or "numeric")
        {
            return $"{lower}({precision},{scale})";
        }

        return lower;
    }

    private static bool RoutineDefinitionEquals(string actual, string expected, string keyword)
    {
        var normalizedActual = NormalizeRoutineDefinition(actual, keyword);
        var normalizedExpected = NormalizeRoutineDefinition(expected, keyword);
        return string.Equals(normalizedActual, normalizedExpected, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeRoutineDefinition(string sql, string keyword)
    {
        var normalized = Regex.Replace(
            sql.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Replace("[", string.Empty, StringComparison.Ordinal)
                .Replace("]", string.Empty, StringComparison.Ordinal),
            @"\s+",
            " ").Trim();
        normalized = Regex.Replace(
            normalized,
            $@"^CREATE\s+(?:OR\s+ALTER\s+)?{keyword}",
            $"CREATE {keyword}",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return normalized;
    }
}
