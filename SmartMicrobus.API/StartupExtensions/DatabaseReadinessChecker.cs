using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Infrastructure.Data;
using System.Data;

namespace SmartMicrobus.API.StartupExtensions;

/// <summary>
/// Performs read-only database readiness checks before registering background jobs or serving HTTP traffic.
/// </summary>
internal static class DatabaseReadinessChecker
{
    public static async Task<bool> VerifyReadyAsync(
        IServiceProvider services,
        IConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        var stage = "loading application schema metadata";
        try
        {
            IReadOnlyList<string> compiledMigrations;
            IReadOnlyList<DatabaseSetup.TableIdentifier> expectedTables;
            IReadOnlyList<(string Name, string NormalizedName)> expectedRoles;
            string normalizedAdminRole;

            using (var scope = services.CreateScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var keyNormalizer = scope.ServiceProvider.GetRequiredService<ILookupNormalizer>();

                compiledMigrations = dbContext.Database.GetMigrations().ToList();
                expectedTables = DatabaseSetup.GetExpectedModelTables(dbContext);
                expectedRoles = Enum.GetNames<UserRole>()
                    .Select(role => (role, keyNormalizer.NormalizeName(role) ?? role.ToUpperInvariant()))
                    .ToList();
                normalizedAdminRole = keyNormalizer.NormalizeName(nameof(UserRole.Admin))
                    ?? nameof(UserRole.Admin).ToUpperInvariant();
            }

            var connectionString = configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                Console.Error.WriteLine("Database readiness check failed before startup: ConnectionStrings:DefaultConnection is missing.");
                return false;
            }

            var failures = new List<string>();

            stage = "connecting to database";
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);

            stage = "checking Hangfire schema";
            if (!await DatabaseProvisioner.HangfireSchemaExistsAsync(connection, cancellationToken))
            {
                failures.Add("Hangfire schema is missing or incomplete");
            }
            else if (!await HangfireSchemaVersionExistsAsync(connection, cancellationToken))
            {
                failures.Add("Hangfire schema version row is missing");
            }

            stage = "checking EF migration history";
            var history = await DatabaseSetup.ReadMigrationHistoryAsync(connection, cancellationToken);
            if (!history.TableExists)
            {
                failures.Add("EF migration history table is missing");
            }
            else if (!DatabaseSetup.IsExactMigrationSequence(history.AppliedMigrations, compiledMigrations))
            {
                failures.Add(
                    $"EF migration history does not match application migrations (applied: {history.AppliedMigrations.Count}, expected: {compiledMigrations.Count})");
            }

            stage = "checking application tables";
            var existingTables = await ReadVisibleUserTablesAsync(connection, cancellationToken);
            var missingTablesCount = expectedTables.Count(expected => !existingTables.Contains(expected));
            if (missingTablesCount > 0)
            {
                failures.Add($"Expected application tables are missing ({missingTablesCount})");
            }

            var hasIdentityTables =
                existingTables.Contains(new DatabaseSetup.TableIdentifier("dbo", "AspNetRoles")) &&
                existingTables.Contains(new DatabaseSetup.TableIdentifier("dbo", "AspNetUsers")) &&
                existingTables.Contains(new DatabaseSetup.TableIdentifier("dbo", "AspNetUserRoles"));

            if (hasIdentityTables)
            {
                stage = "checking Identity roles";
                var existingRoles = await ReadNormalizedRoleNamesAsync(connection, cancellationToken);
                var missingRoles = expectedRoles
                    .Where(role => !existingRoles.Contains(role.NormalizedName))
                    .Select(role => role.Name)
                    .ToList();

                if (missingRoles.Count > 0)
                {
                    failures.Add($"Required Identity roles are missing ({string.Join(", ", missingRoles)})");
                }

                stage = "checking bootstrap Admin account";
                if (!await ActiveConfirmedAdminExistsAsync(connection, normalizedAdminRole, cancellationToken))
                {
                    failures.Add("Active confirmed Admin user is missing");
                }
            }

            if (existingTables.Contains(new DatabaseSetup.TableIdentifier("dbo", "ReportReasons")))
            {
                stage = "checking report reasons catalog";
                if (!await ValidReportReasonsExistAsync(connection, cancellationToken))
                {
                    failures.Add("Report reasons catalog is empty");
                }
            }

            if (failures.Count > 0)
            {
                Console.Error.WriteLine(
                    "Database readiness check failed before startup: " +
                    string.Join("; ", failures) +
                    ". Run --provision-database and --migrate-and-seed before starting the API.");
                return false;
            }

            return true;
        }
        catch (Exception ex) when (DatabaseSetup.FindSqlException(ex) is { } sqlEx)
        {
            var hint = sqlEx.Number switch
            {
                18456 => " Authentication failed for runtime database login.",
                229 => " Runtime database login lacks required read permissions.",
                4060 => " Target database is unavailable.",
                _ => string.Empty
            };
            Console.Error.WriteLine($"Database readiness check failed while {stage} (SQL error {sqlEx.Number}).{hint}");
            return false;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Database readiness check failed while {stage} ({ex.GetType().Name}).");
            return false;
        }
    }

    private static async Task<bool> HangfireSchemaVersionExistsAsync(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("SELECT TOP (1) [Version] FROM [HangFire].[Schema];", connection);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is not null and not DBNull;
    }

    private static async Task<HashSet<DatabaseSetup.TableIdentifier>> ReadVisibleUserTablesAsync(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT s.[name], t.[name]
            FROM sys.tables t
            INNER JOIN sys.schemas s ON s.[schema_id] = t.[schema_id]
            WHERE t.[is_ms_shipped] = 0;
            """;

        var tables = new HashSet<DatabaseSetup.TableIdentifier>();
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tables.Add(new DatabaseSetup.TableIdentifier(reader.GetString(0), reader.GetString(1)));
        }

        return tables;
    }

    private static async Task<HashSet<string>> ReadNormalizedRoleNamesAsync(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
        const string sql = "SELECT [NormalizedName] FROM [dbo].[AspNetRoles] WHERE [NormalizedName] IS NOT NULL;";
        var roles = new HashSet<string>(StringComparer.Ordinal);

        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            roles.Add(reader.GetString(0));
        }

        return roles;
    }

    private static async Task<bool> ActiveConfirmedAdminExistsAsync(
        SqlConnection connection,
        string normalizedAdminRole,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT CASE WHEN EXISTS (
                SELECT 1
                FROM [dbo].[AspNetUsers] u
                INNER JOIN [dbo].[AspNetUserRoles] ur ON ur.[UserId] = u.[Id]
                INNER JOIN [dbo].[AspNetRoles] r ON r.[Id] = ur.[RoleId]
                WHERE r.[NormalizedName] = @adminRole
                  AND u.[IsDeleted] = 0
                  AND u.[PhoneNumberConfirmed] = 1
                  AND u.[PasswordHash] IS NOT NULL
                  AND LEN(u.[PasswordHash]) > 0
                  AND u.[PhoneNumber] IS NOT NULL
                  AND LEN(u.[PhoneNumber]) > 0
            ) THEN 1 ELSE 0 END;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@adminRole", SqlDbType.NVarChar, 256).Value = normalizedAdminRole;
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is 1;
    }

    private static async Task<bool> ValidReportReasonsExistAsync(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT COUNT(1)
            FROM [dbo].[ReportReasons]
            WHERE [Id] > 0
              AND LEN(LTRIM(RTRIM([NameAr]))) > 0
              AND LEN(LTRIM(RTRIM([NameEn]))) > 0;
            """;

        await using var command = new SqlCommand(sql, connection);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is int count && count > 0;
    }
}
