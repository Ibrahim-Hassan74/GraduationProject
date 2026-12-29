using Hangfire.SqlServer;
using Microsoft.Data.SqlClient;
using System.Data;

namespace SmartMicrobus.API.StartupExtensions;

/// <summary>
/// Provisions the SQL Server database, dedicated logins/users, Hangfire schema, and runtime DML grants.
/// </summary>
internal static class DatabaseProvisioner
{
    private const string ProvisionFlag = "--provision-database";
    internal const int MaxSqlPasswordLength = 128;

    internal const string DefaultServer = "sqlserver";
    internal const string DatabaseName = "SmartMicrobusDb";
    internal const string AppLoginName = "wasla_app";
    internal const string MigratorLoginName = "wasla_migrator";

    internal const string ServerEnvVar = "WASLA_DB_SERVER";
    internal const string DatabaseEnvVar = "WASLA_DB_NAME";
    internal const string AppUserEnvVar = "WASLA_DB_USER";
    internal const string TrustServerCertificateEnvVar = "WASLA_DB_TRUST_SERVER_CERTIFICATE";

    private const string SaPasswordEnvVar = "MSSQL_SA_PASSWORD";
    internal const string AppPasswordEnvVar = "WASLA_APP_PASSWORD";
    internal const string MigratorPasswordEnvVar = "WASLA_MIGRATOR_PASSWORD";

    public static bool HasProvisionFlag(string[] args) =>
        args.Any(arg => arg.Equals(ProvisionFlag, StringComparison.OrdinalIgnoreCase));

    public static async Task<int> RunFromEnvironmentAsync(CancellationToken cancellationToken = default)
    {
        var server = Environment.GetEnvironmentVariable(ServerEnvVar);
        if (string.IsNullOrWhiteSpace(server))
        {
            server = DefaultServer;
        }

        var saPassword = Environment.GetEnvironmentVariable(SaPasswordEnvVar);
        var appPassword = Environment.GetEnvironmentVariable(AppPasswordEnvVar);
        var migratorPassword = Environment.GetEnvironmentVariable(MigratorPasswordEnvVar);

        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(saPassword)) missing.Add(SaPasswordEnvVar);
        if (string.IsNullOrWhiteSpace(appPassword)) missing.Add(AppPasswordEnvVar);
        if (string.IsNullOrWhiteSpace(migratorPassword)) missing.Add(MigratorPasswordEnvVar);

        if (missing.Count > 0)
        {
            Console.Error.WriteLine("Missing required provisioning environment variables: " + string.Join(", ", missing));
            return 1;
        }

        var tooLong = new List<string>();
        if (saPassword!.Length > MaxSqlPasswordLength) tooLong.Add(SaPasswordEnvVar);
        if (appPassword!.Length > MaxSqlPasswordLength) tooLong.Add(AppPasswordEnvVar);
        if (migratorPassword!.Length > MaxSqlPasswordLength) tooLong.Add(MigratorPasswordEnvVar);

        if (tooLong.Count > 0)
        {
            Console.Error.WriteLine($"Provisioning passwords exceed SQL Server's {MaxSqlPasswordLength}-character limit: " + string.Join(", ", tooLong));
            return 1;
        }

        if (saPassword == appPassword || saPassword == migratorPassword || appPassword == migratorPassword)
        {
            Console.Error.WriteLine("Provisioning requires a different password for each SQL login.");
            return 1;
        }

        var step = "initializing provisioning";
        try
        {
            step = "connecting to master as sa";
            var saMasterConnectionString = BuildConnectionString(server, "master", "sa", saPassword);
            await using (var masterConnection = new SqlConnection(saMasterConnectionString))
            {
                await masterConnection.OpenAsync(cancellationToken);

                step = "ensuring target database exists";
                await EnsureDatabaseExistsAsync(masterConnection, cancellationToken);

                step = $"ensuring login '{MigratorLoginName}' exists";
                await EnsureLoginExistsAsync(masterConnection, MigratorLoginName, migratorPassword, cancellationToken);

                step = $"ensuring login '{AppLoginName}' exists";
                await EnsureLoginExistsAsync(masterConnection, AppLoginName, appPassword, cancellationToken);
            }

            // Check existing credentials before granting any privileges on a reused volume.
            foreach (var (login, password) in new[] { (MigratorLoginName, migratorPassword), (AppLoginName, appPassword) })
            {
                step = $"verifying '{login}' on master";
                await using var check = new SqlConnection(BuildConnectionString(server, "master", login, password));
                await check.OpenAsync(cancellationToken);
                await using var role = new SqlCommand("SELECT IS_SRVROLEMEMBER('sysadmin');", check);
                if (await role.ExecuteScalarAsync(cancellationToken) is not 0)
                {
                    Console.Error.WriteLine("Provisioning refused a privileged SQL login.");
                    return 1;
                }
            }

            step = $"connecting to '{DatabaseName}' as sa";
            var saTargetConnectionString = BuildConnectionString(server, DatabaseName, "sa", saPassword);
            await using (var targetConnection = new SqlConnection(saTargetConnectionString))
            {
                await targetConnection.OpenAsync(cancellationToken);

                step = "configuring database users and migrator role";
                await EnsureDatabaseUsersAsync(targetConnection, cancellationToken);
            }

            step = $"verifying '{MigratorLoginName}' credentials";
            var migratorConnectionString = BuildConnectionString(server, DatabaseName, MigratorLoginName, migratorPassword);
            await using (var migratorConnection = new SqlConnection(migratorConnectionString))
            {
                await migratorConnection.OpenAsync(cancellationToken);

                step = "checking Hangfire schema";
                if (!await HangfireSchemaExistsAsync(migratorConnection, cancellationToken))
                {
                    step = "initializing Hangfire schema via migrator";
                    _ = new SqlServerStorage(migratorConnectionString, new SqlServerStorageOptions
                    {
                        PrepareSchemaIfNecessary = true
                    });

                    step = "verifying Hangfire schema after initialization";
                    if (!await HangfireSchemaExistsAsync(migratorConnection, cancellationToken))
                    {
                        Console.Error.WriteLine("Database provisioning failed: Hangfire schema could not be verified after initialization.");
                        return 1;
                    }
                }

                step = $"granting runtime DML permissions to '{AppLoginName}'";
                await GrantRuntimeDmlPermissionsAsync(migratorConnection, cancellationToken);
            }

            step = $"verifying '{AppLoginName}' credentials and Hangfire read access";
            var appConnectionString = BuildConnectionString(server, DatabaseName, AppLoginName, appPassword);
            await using (var appConnection = new SqlConnection(appConnectionString))
            {
                await appConnection.OpenAsync(cancellationToken);
                if (!await VerifyAppRuntimeAccessAsync(appConnection, cancellationToken))
                {
                    Console.Error.WriteLine("Database provisioning failed: Hangfire schema version row could not be read by runtime login.");
                    return 1;
                }
            }

            Console.WriteLine("Database provisioning completed successfully.");
            return 0;
        }
        catch (SqlException ex)
        {
            var hint = ex.Number switch
            {
                18456 => " Authentication failed; when reusing an existing SQL Server volume, supply the original password for that login.",
                15116 or 15118 or 15119 => " Password did not satisfy SQL Server password policy requirements.",
                _ => string.Empty
            };
            Console.Error.WriteLine($"Database provisioning failed while {step} (SQL error {ex.Number}).{hint}");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Database provisioning failed while {step} ({ex.GetType().Name}).");
            return 1;
        }
    }

    internal static string BuildConnectionString(
        string server,
        string database,
        string userId,
        string password,
        bool trustServerCertificate = true)
    {
        return new SqlConnectionStringBuilder
        {
            DataSource = server,
            InitialCatalog = database,
            UserID = userId,
            Password = password,
            Encrypt = true,
            TrustServerCertificate = trustServerCertificate,
            Pooling = false,
            ConnectTimeout = 15
        }.ConnectionString;
    }

    private static async Task EnsureDatabaseExistsAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        const string sql = """
            IF DB_ID(@db) IS NULL
            BEGIN
                DECLARE @sql nvarchar(max) = N'CREATE DATABASE ' + QUOTENAME(@db) + N';';
                EXEC sys.sp_executesql @sql;
            END
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@db", SqlDbType.NVarChar, 128).Value = DatabaseName;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task EnsureLoginExistsAsync(
        SqlConnection connection,
        string loginName,
        string password,
        CancellationToken cancellationToken)
    {
        const string sql = """
            IF SUSER_ID(@login) IS NULL
            BEGIN
                DECLARE @quotedPassword nvarchar(260) = QUOTENAME(@password, N'''');
                IF @quotedPassword IS NULL
                    THROW 50001, 'Invalid login password length.', 1;

                DECLARE @sql nvarchar(max) =
                    N'CREATE LOGIN ' + QUOTENAME(@login)
                    + N' WITH PASSWORD = N' + @quotedPassword
                    + N', CHECK_POLICY = ON, CHECK_EXPIRATION = OFF, DEFAULT_DATABASE = ' + QUOTENAME(@db) + N';';
                EXEC sys.sp_executesql @sql;
            END
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@login", SqlDbType.NVarChar, 128).Value = loginName;
        command.Parameters.Add("@password", SqlDbType.NVarChar, MaxSqlPasswordLength).Value = password;
        command.Parameters.Add("@db", SqlDbType.NVarChar, 128).Value = DatabaseName;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task EnsureDatabaseUsersAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        const string sql = """
            IF EXISTS (SELECT 1 FROM sys.database_principals
                       WHERE (name = @migrator AND sid <> SUSER_SID(@migrator))
                          OR (name = @app AND sid <> SUSER_SID(@app)))
                THROW 50002, 'Existing database users do not map to the expected logins.', 1;

            IF DATABASE_PRINCIPAL_ID(@migrator) IS NULL
            BEGIN
                DECLARE @createMigratorSql nvarchar(max) =
                    N'CREATE USER ' + QUOTENAME(@migrator) + N' FOR LOGIN ' + QUOTENAME(@migrator) + N';';
                EXEC sys.sp_executesql @createMigratorSql;
            END

            IF COALESCE(IS_ROLEMEMBER(N'db_owner', @migrator), 0) <> 1
            BEGIN
                DECLARE @addRoleSql nvarchar(max) =
                    N'ALTER ROLE [db_owner] ADD MEMBER ' + QUOTENAME(@migrator) + N';';
                EXEC sys.sp_executesql @addRoleSql;
            END

            IF DATABASE_PRINCIPAL_ID(@app) IS NULL
            BEGIN
                DECLARE @createAppSql nvarchar(max) =
                    N'CREATE USER ' + QUOTENAME(@app)
                    + N' FOR LOGIN ' + QUOTENAME(@app)
                    + N' WITH DEFAULT_SCHEMA = [dbo];';
                EXEC sys.sp_executesql @createAppSql;
            END
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@migrator", SqlDbType.NVarChar, 128).Value = MigratorLoginName;
        command.Parameters.Add("@app", SqlDbType.NVarChar, 128).Value = AppLoginName;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal static async Task<bool> HangfireSchemaExistsAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT CASE
                WHEN SCHEMA_ID(N'HangFire') IS NOT NULL
                 AND OBJECT_ID(N'[HangFire].[Schema]', N'U') IS NOT NULL
                 AND OBJECT_ID(N'[HangFire].[Job]', N'U') IS NOT NULL
                 AND OBJECT_ID(N'[HangFire].[Server]', N'U') IS NOT NULL
                THEN 1
                ELSE 0
            END;
            """;

        await using var command = new SqlCommand(sql, connection);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is int count && count == 1;
    }

    private static async Task GrantRuntimeDmlPermissionsAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        const string sql = """
            DECLARE @grantSql nvarchar(max) =
                N'GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[dbo] TO ' + QUOTENAME(@app) + N';'
                + N'GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[HangFire] TO ' + QUOTENAME(@app) + N';';
            EXEC sys.sp_executesql @grantSql;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@app", SqlDbType.NVarChar, 128).Value = AppLoginName;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<bool> VerifyAppRuntimeAccessAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        const string sql = """
            IF IS_MEMBER('db_owner') <> 0 OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CREATE TABLE') <> 0
                THROW 50003, 'Runtime login has excessive permissions.', 1;
            SELECT TOP (1) [Version] FROM [HangFire].[Schema];
            """;
        await using var command = new SqlCommand(sql, connection);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is not null and not DBNull;
    }
}
