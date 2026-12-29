using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SmartMicrobus.Core.Domain.IdentityEntities;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Infrastructure.Data;
using System.Data;
using System.Globalization;
using System.Text.Json;

namespace SmartMicrobus.API.StartupExtensions;

/// <summary>
/// Runs serialized, guarded EF Core migrations and transactional initial seeding using the restricted migrator login.
/// </summary>
internal static class DatabaseSetup
{
    private const string MigrateAndSeedFlag = "--migrate-and-seed";

    internal const string BootstrapPhoneEnvVar = "WASLA_BOOTSTRAP_PHONE";
    internal const string BootstrapNameEnvVar = "WASLA_BOOTSTRAP_NAME";
    internal const string BootstrapPasswordEnvVar = "WASLA_BOOTSTRAP_PASSWORD";
    internal const string ReportReasonsJsonEnvVar = "WASLA_REPORT_REASONS_JSON";

    internal const string Wave1BaselineMigrationId = "20260621120645_FixRelationBetweenManagerAndStation";
    private const string TripStationBoundaryMigrationId = "20260323225935_AddStationIdToTrip";
    private const string RouteEndpointsBoundaryMigrationId = "20260427111045_Add_From_To_Stations_To_Route";

    private const string AppLockResource = "Wasla_Database_MigrateAndSeed";
    private const string AppLockPrincipal = "public";
    private const int AppLockTimeoutMs = 60_000;
    private const int AppLockCommandTimeoutSeconds = 90;
    private const int MaxDisplayNameLength = 200;
    private const int MaxReasonNameLength = 200;

    private static readonly TableIdentifier[] Wave1CoreTables =
    [
        new("dbo", "AspNetRoles"),
        new("dbo", "AspNetUsers"),
        new("dbo", "AspNetUserRoles"),
        new("dbo", "ReportReasons"),
        new("dbo", "Stations"),
        new("dbo", "Routes"),
        new("dbo", "Queues"),
        new("dbo", "QueueItems"),
        new("dbo", "Trips"),
        new("dbo", "Drivers"),
        new("dbo", "Microbuses"),
        new("dbo", "Managers"),
        new("dbo", "Staff"),
        new("dbo", "Passangers"),
        new("dbo", "DriverReports"),
        new("dbo", "DriverReportReasons"),
        new("dbo", "FavoriteRoute"),
        new("dbo", "Photos")
    ];

    public static bool HasMigrateAndSeedFlag(string[] args) =>
        args.Any(arg => arg.Equals(MigrateAndSeedFlag, StringComparison.OrdinalIgnoreCase));

    public static async Task<int> RunFromEnvironmentAsync(CancellationToken cancellationToken = default)
    {
        var stage = "validating setup inputs";
        try
        {
            var input = ParseSetupInputFromEnvironment();

            stage = $"connecting to '{DatabaseProvisioner.DatabaseName}' as '{DatabaseProvisioner.MigratorLoginName}'";
            var migratorConnectionString = DatabaseProvisioner.BuildConnectionString(
                input.Server,
                DatabaseProvisioner.DatabaseName,
                DatabaseProvisioner.MigratorLoginName,
                input.MigratorPassword,
                input.TrustServerCertificate);

            await using var lockConnection = new SqlConnection(migratorConnectionString);
            await lockConnection.OpenAsync(cancellationToken);

            stage = $"verifying '{DatabaseProvisioner.MigratorLoginName}' privileges";
            await EnsureNonSysadminLoginAsync(lockConnection, cancellationToken);

            var lockAcquired = false;
            try
            {
                stage = "acquiring SQL session applock";
                await AcquireSessionAppLockAsync(lockConnection, cancellationToken);
                lockAcquired = true;

                stage = "building setup services";
                await using var serviceProvider = BuildSetupServiceProvider(migratorConnectionString);
                using var scope = serviceProvider.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

                stage = "loading EF migration metadata";
                var compiledMigrations = dbContext.Database.GetMigrations().ToList();
                var wave1BaselineIndex = compiledMigrations.FindIndex(
                    id => string.Equals(id, Wave1BaselineMigrationId, StringComparison.Ordinal));
                if (wave1BaselineIndex < 0)
                {
                    throw new DatabaseSetupException(
                        stage,
                        $"Wave 1 baseline migration '{Wave1BaselineMigrationId}' was not found in EF migration metadata.");
                }

                var expectedModelTables = GetExpectedModelTables(dbContext);

                stage = "inspecting existing database state";
                var history = await ReadMigrationHistoryAsync(lockConnection, cancellationToken);
                var appTables = await ReadApplicationTablesAsync(lockConnection, cancellationToken);

                stage = "evaluating migration preflight";
                var plan = EvaluatePreflight(
                    history,
                    appTables,
                    compiledMigrations,
                    wave1BaselineIndex,
                    expectedModelTables,
                    input);

                if (plan == MigrationPlan.ApplyMigrations)
                {
                    await EnsureSessionAppLockHeldAsync(lockConnection, cancellationToken);

                    stage = "applying EF Core migrations";
                    await dbContext.Database.MigrateAsync(cancellationToken);

                    stage = "verifying applied EF Core migrations";
                    var postHistory = await ReadMigrationHistoryAsync(lockConnection, cancellationToken);
                    var postTables = await ReadApplicationTablesAsync(lockConnection, cancellationToken);

                    if (!postHistory.TableExists ||
                        !IsExactMigrationSequence(postHistory.AppliedMigrations, compiledMigrations))
                    {
                        throw new DatabaseSetupException(
                            stage,
                            $"Applied EF migration history does not match compiled migrations (applied: {postHistory.AppliedMigrations.Count}, expected: {compiledMigrations.Count}).");
                    }

                    var missingTables = FindMissingTables(expectedModelTables, postTables);
                    if (missingTables.Count > 0)
                    {
                        throw new DatabaseSetupException(
                            stage,
                            $"Expected application tables are missing after migration ({missingTables.Count}: {string.Join(", ", missingTables)}).");
                    }
                }

                stage = "running seed transaction";
                await SeedInSingleTransactionAsync(
                    lockConnection,
                    scope.ServiceProvider,
                    dbContext,
                    input,
                    nextStage => stage = nextStage,
                    cancellationToken);
            }
            finally
            {
                if (lockAcquired)
                {
                    await ReleaseSessionAppLockBestEffortAsync(lockConnection);
                }
            }

            Console.WriteLine("Database migration and seeding completed successfully.");
            return 0;
        }
        catch (DatabaseSetupException ex)
        {
            Console.Error.WriteLine($"Database setup failed while {ex.Stage}: {ex.SanitizedMessage}");
            return 1;
        }
        catch (Exception ex) when (FindSqlException(ex) is { } sqlEx)
        {
            var hint = sqlEx.Number switch
            {
                18456 => " Authentication failed for migrator login.",
                229 or 262 => " Migrator login lacks required database permissions.",
                4060 => " Target database is unavailable; run --provision-database first.",
                -2 => " SQL command timed out.",
                _ => string.Empty
            };
            Console.Error.WriteLine($"Database setup failed while {stage} (SQL error {sqlEx.Number}).{hint}");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Database setup failed while {stage} ({ex.GetType().Name}).");
            return 1;
        }
    }

    private static SetupInput ParseSetupInputFromEnvironment()
    {
        const string stage = "validating setup inputs";
        static string? Input(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value ? value : null;
        static string Required(string key) => Input(key) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new DatabaseSetupException(stage, $"Missing {key}.");

        var server = Input(DatabaseProvisioner.ServerEnvVar) ?? DatabaseProvisioner.DefaultServer;
        var trust = !bool.TryParse(Input(DatabaseProvisioner.TrustServerCertificateEnvVar), out var parsedTrust) || parsedTrust;
        var password = Required(DatabaseProvisioner.MigratorPasswordEnvVar);
        if (password.Length > DatabaseProvisioner.MaxSqlPasswordLength)
            throw new DatabaseSetupException(stage, $"{DatabaseProvisioner.MigratorPasswordEnvVar} exceeds the SQL login length limit.");

        var phone = Input(BootstrapPhoneEnvVar);
        var name = Input(BootstrapNameEnvVar)?.Trim();
        var initialPassword = Input(BootstrapPasswordEnvVar);
        if (phone is null && (name is not null || initialPassword is not null))
            throw new DatabaseSetupException(stage, $"{BootstrapPhoneEnvVar} is required with bootstrap credentials.");
        if (phone is not null && !IsNormalizedEgyptianPhone(phone))
            throw new DatabaseSetupException(stage, $"{BootstrapPhoneEnvVar} must be 201 followed by nine digits.");
        if (name is not null && (name.Length is 0 or > MaxDisplayNameLength || name.Any(char.IsControl)))
            throw new DatabaseSetupException(stage, $"Invalid {BootstrapNameEnvVar}.");
        if (initialPassword is not null && string.IsNullOrWhiteSpace(initialPassword))
            throw new DatabaseSetupException(stage, $"Invalid {BootstrapPasswordEnvVar}.");

        return new SetupInput(server, password, trust, phone, name, initialPassword,
            ParseAndValidateReportReasons(Required(ReportReasonsJsonEnvVar)));
    }

    private static bool IsNormalizedEgyptianPhone(string value) =>
        value.Length == 12 && value.StartsWith("201", StringComparison.Ordinal) && value.All(char.IsAsciiDigit);

    private static IReadOnlyList<ReportReasonSeed> ParseAndValidateReportReasons(string json)
    {
        const string stage = "validating report reasons catalog";
        ReportReasonSeed[]? entries;
        try
        {
            entries = JsonSerializer.Deserialize<ReportReasonSeed[]>(json, new JsonSerializerOptions
            {
                AllowDuplicateProperties = false,
                RespectRequiredConstructorParameters = true,
                UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
            });
        }
        catch (JsonException)
        {
            throw new DatabaseSetupException(stage, $"{ReportReasonsJsonEnvVar} must be a JSON array of {{Id, NameAr, NameEn}} objects.");
        }

        if (entries is not { Length: > 0 })
            throw new DatabaseSetupException(stage, $"{ReportReasonsJsonEnvVar} must contain at least one report reason.");

        var ids = new HashSet<int>();
        var arabic = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var english = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reasons = new List<ReportReasonSeed>();
        foreach (var reason in entries)
        {
            if (reason is null || reason.Id <= 0 || !ids.Add(reason.Id))
                throw new DatabaseSetupException(stage, "Each reason must have a unique positive integer Id.");

            var ar = ValidateLabel(reason.NameAr, arabic, "NameAr");
            var en = ValidateLabel(reason.NameEn, english, "NameEn");
            reasons.Add(new ReportReasonSeed(reason.Id, ar, en));
        }
        return reasons;

        static string ValidateLabel(string? label, HashSet<string> used, string field)
        {
            var value = label?.Trim();
            if (string.IsNullOrEmpty(value) || value.Length > MaxReasonNameLength ||
                value.Any(char.IsControl) || !used.Add(value))
                throw new DatabaseSetupException(stage, $"{field} must be unique and contain 1 to {MaxReasonNameLength} printable characters.");
            return value;
        }
    }

    private static ServiceProvider BuildSetupServiceProvider(string migratorConnectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IDataProtectionProvider, EphemeralDataProtectionProvider>();
        services.AddApplicationLocalization();
        services.AddApplicationDatabase(migratorConnectionString);
        services.AddIdentityCore<ApplicationUser>(ConfigureServiceCollection.ConfigureIdentityOptions)
            .AddRoles<ApplicationRole>()
            .ConfigureIdentityStores();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true
        });
    }

    private static async Task EnsureNonSysadminLoginAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("SELECT IS_SRVROLEMEMBER('sysadmin');", connection);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        if (result is not 0)
        {
            throw new DatabaseSetupException(
                $"verifying '{DatabaseProvisioner.MigratorLoginName}' privileges",
                "Setup refused a privileged SQL login.");
        }
    }

    private static async Task AcquireSessionAppLockAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        const string sql = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = @resource,
                @LockMode = N'Exclusive',
                @LockOwner = N'Session',
                @LockTimeout = @timeoutMs,
                @DbPrincipal = @principal;
            SELECT @result;
            """;

        await using var command = new SqlCommand(sql, connection)
        {
            CommandTimeout = AppLockCommandTimeoutSeconds
        };
        command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = AppLockResource;
        command.Parameters.Add("@timeoutMs", SqlDbType.Int).Value = AppLockTimeoutMs;
        command.Parameters.Add("@principal", SqlDbType.NVarChar, 128).Value = AppLockPrincipal;

        var result = await command.ExecuteScalarAsync(cancellationToken);
        if (result is not int code || code < 0)
        {
            var codeLabel = result is int c ? c.ToString(CultureInfo.InvariantCulture) : "unknown";
            throw new DatabaseSetupException(
                "acquiring SQL session applock",
                $"Could not acquire exclusive SQL session applock (code {codeLabel}).");
        }
    }

    private static async Task EnsureSessionAppLockHeldAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        if (connection.State != ConnectionState.Open)
        {
            throw new DatabaseSetupException(
                "verifying SQL session applock",
                "Setup lock connection is no longer open.");
        }

        const string sql = "SELECT APPLOCK_MODE(@principal, @resource, N'Session');";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@principal", SqlDbType.NVarChar, 128).Value = AppLockPrincipal;
        command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = AppLockResource;

        var mode = await command.ExecuteScalarAsync(cancellationToken) as string;
        if (!string.Equals(mode, "Exclusive", StringComparison.OrdinalIgnoreCase))
        {
            throw new DatabaseSetupException(
                "verifying SQL session applock",
                "Exclusive SQL session applock is no longer held.");
        }
    }

    private static async Task ReleaseSessionAppLockBestEffortAsync(SqlConnection connection)
    {
        if (connection.State != ConnectionState.Open)
        {
            return;
        }

        try
        {
            const string sql = """
                EXEC sys.sp_releaseapplock
                    @Resource = @resource,
                    @LockOwner = N'Session',
                    @DbPrincipal = @principal;
                """;

            await using var command = new SqlCommand(sql, connection);
            command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = AppLockResource;
            command.Parameters.Add("@principal", SqlDbType.NVarChar, 128).Value = AppLockPrincipal;
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }
        catch
        {
            // Closing the non-pooled session connection releases the session applock automatically.
        }
    }

    internal static IReadOnlyList<TableIdentifier> GetExpectedModelTables(ApplicationDbContext dbContext)
    {
        return dbContext.Model.GetEntityTypes()
            .Select(entityType => new TableIdentifier(
                entityType.GetSchema() ?? "dbo",
                entityType.GetTableName() ?? string.Empty))
            .Where(t => !string.IsNullOrWhiteSpace(t.Table))
            .Distinct()
            .OrderBy(t => t.Schema, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Table, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static async Task<MigrationHistorySnapshot> ReadMigrationHistoryAsync(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
        const string existsSql = "SELECT CASE WHEN OBJECT_ID(N'[dbo].[__EFMigrationsHistory]', N'U') IS NOT NULL THEN 1 ELSE 0 END;";
        await using (var existsCmd = new SqlCommand(existsSql, connection))
        {
            var exists = await existsCmd.ExecuteScalarAsync(cancellationToken);
            if (exists is not 1)
            {
                return new MigrationHistorySnapshot(false, Array.Empty<string>());
            }
        }

        const string selectSql = "SELECT [MigrationId] FROM [dbo].[__EFMigrationsHistory] ORDER BY [MigrationId] ASC;";
        var migrations = new List<string>();
        await using (var selectCmd = new SqlCommand(selectSql, connection))
        await using (var reader = await selectCmd.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                migrations.Add(reader.GetString(0));
            }
        }

        migrations.Sort(StringComparer.OrdinalIgnoreCase);
        return new MigrationHistorySnapshot(true, migrations);
    }

    private static async Task<IReadOnlyList<TableRowCount>> ReadApplicationTablesAsync(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                s.[name] AS SchemaName,
                t.[name] AS TableName,
                COALESCE(SUM(CASE WHEN p.[index_id] IN (0, 1) THEN p.[rows] ELSE 0 END), 0) AS [RowCount]
            FROM sys.tables t
            INNER JOIN sys.schemas s ON s.[schema_id] = t.[schema_id]
            LEFT JOIN sys.partitions p ON p.[object_id] = t.[object_id]
            WHERE t.[is_ms_shipped] = 0
              AND s.[name] <> N'HangFire'
              AND NOT (s.[name] = N'dbo' AND t.[name] IN (N'__EFMigrationsHistory', N'sysdiagrams'))
            GROUP BY s.[name], t.[name]
            ORDER BY s.[name], t.[name];
            """;

        var tables = new List<TableRowCount>();
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tables.Add(new TableRowCount(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt64(2)));
        }

        return tables;
    }

    internal static bool IsExactMigrationSequence(IReadOnlyList<string> applied, IReadOnlyList<string> expected) =>
        applied.SequenceEqual(expected, StringComparer.Ordinal);

    private static MigrationPlan EvaluatePreflight(
        MigrationHistorySnapshot history,
        IReadOnlyList<TableRowCount> appTables,
        IReadOnlyList<string> compiledMigrations,
        int wave1BaselineIndex,
        IReadOnlyList<TableIdentifier> expectedModelTables,
        SetupInput input)
    {
        const string stage = "validating migration history";

        // 1. Fresh provisioned database with no applied migrations and no application tables.
        if (history.AppliedMigrations.Count == 0 && appTables.Count == 0)
        {
            var missingBootstrap = GetMissingBootstrapEnvVars(input);
            if (missingBootstrap.Count > 0)
            {
                throw new DatabaseSetupException(
                    "validating bootstrap admin inputs",
                    "Missing required bootstrap admin environment variables for initial setup: " +
                    string.Join(", ", missingBootstrap) + ".");
            }

            return MigrationPlan.ApplyMigrations;
        }

        // 2. Application tables exist without any EF migration history.
        if (history.AppliedMigrations.Count == 0 && appTables.Count > 0)
        {
            throw new DatabaseSetupException(
                stage,
                $"Found {appTables.Count} application table(s) without EF migration history ({FormatTableCountSummary(appTables)}). No changes were applied.");
        }

        // 3. Unrecognized, future, duplicate, or gapped migration history.
        if (!history.AppliedMigrations.SequenceEqual(compiledMigrations.Take(history.AppliedMigrations.Count), StringComparer.Ordinal))
        {
            var compiledSet = new HashSet<string>(compiledMigrations, StringComparer.Ordinal);
            var unknownCount = history.AppliedMigrations.Count(id => !compiledSet.Contains(id));
            throw new DatabaseSetupException(
                stage,
                $"Unrecognized or inconsistent EF migration history (applied: {history.AppliedMigrations.Count}, expected: {compiledMigrations.Count}, unknown: {unknownCount}; {FormatTableCountSummary(appTables)}). No changes were applied.");
        }

        // 4. Partial pre-Wave1 migration history (before 20260621120645_FixRelationBetweenManagerAndStation).
        var wave1RequiredCount = wave1BaselineIndex + 1;
        if (history.AppliedMigrations.Count < wave1RequiredCount)
        {
            var lastApplied = history.AppliedMigrations[^1];
            var nextPending = compiledMigrations[history.AppliedMigrations.Count];
            var pendingPreWave1 = compiledMigrations
                .Skip(history.AppliedMigrations.Count)
                .Take(wave1RequiredCount - history.AppliedMigrations.Count)
                .ToList();

            var boundariesAhead = new List<string>();
            if (pendingPreWave1.Contains(TripStationBoundaryMigrationId, StringComparer.Ordinal))
            {
                boundariesAhead.Add(TripStationBoundaryMigrationId);
            }

            if (pendingPreWave1.Contains(RouteEndpointsBoundaryMigrationId, StringComparer.Ordinal))
            {
                boundariesAhead.Add(RouteEndpointsBoundaryMigrationId);
            }

            var boundarySuffix = boundariesAhead.Count > 0
                ? $", unverified boundaries ahead: {string.Join(", ", boundariesAhead)}"
                : string.Empty;

            throw new DatabaseSetupException(
                stage,
                $"Blocked partial pre-Wave1 database at '{lastApplied}' (next pending: '{nextPending}', applied: {history.AppliedMigrations.Count}/{compiledMigrations.Count}{boundarySuffix}; {FormatTableCountSummary(appTables)}). No changes were applied.");
        }

        // 5. Exact recognized full migration history rerun.
        if (history.AppliedMigrations.Count == compiledMigrations.Count)
        {
            var missingTables = FindMissingTables(expectedModelTables, appTables);
            if (missingTables.Count > 0)
            {
                throw new DatabaseSetupException(
                    "validating database schema",
                    $"EF migration history matches '{compiledMigrations[^1]}', but {missingTables.Count} expected application table(s) are missing ({string.Join(", ", missingTables)}). No changes were applied.");
            }

            return MigrationPlan.SkipMigrations;
        }

        // 6. Supported forward upgrade from Wave 1 baseline (or later) to newer reviewed migrations.
        var missingCoreTables = FindMissingTables(Wave1CoreTables, appTables);
        if (missingCoreTables.Count > 0)
        {
            throw new DatabaseSetupException(
                "validating database schema",
                $"EF migration history claims '{history.AppliedMigrations[^1]}' is applied, but {missingCoreTables.Count} Wave 1 baseline table(s) are missing ({string.Join(", ", missingCoreTables)}). No changes were applied.");
        }

        return MigrationPlan.ApplyMigrations;
    }

    private static IReadOnlyList<string> FindMissingTables(
        IEnumerable<TableIdentifier> expectedTables,
        IReadOnlyList<TableRowCount> existingTables)
    {
        var existingSet = new HashSet<TableIdentifier>(
            existingTables.Select(t => new TableIdentifier(t.Schema, t.Table)));

        return expectedTables
            .Where(expected => !existingSet.Contains(expected))
            .Select(t => $"{t.Schema}.{t.Table}")
            .ToList();
    }

    private static string FormatTableCountSummary(IReadOnlyList<TableRowCount> tables)
    {
        var totalRows = tables.Sum(t => t.RowCount);
        return $"tables: {tables.Count}, total rows: {totalRows}, populated tables: {tables.Count(t => t.RowCount > 0)}";
    }

    private static List<string> GetMissingBootstrapEnvVars(SetupInput input)
    {
        var missing = new List<string>();
        if (input.BootstrapPhone is null) missing.Add(BootstrapPhoneEnvVar);
        if (input.BootstrapName is null) missing.Add(BootstrapNameEnvVar);
        if (input.BootstrapPassword is null) missing.Add(BootstrapPasswordEnvVar);
        return missing;
    }

    private static async Task SeedInSingleTransactionAsync(
        SqlConnection lockConnection,
        IServiceProvider scopedServices,
        ApplicationDbContext dbContext,
        SetupInput input,
        Action<string> setStage,
        CancellationToken cancellationToken)
    {
        await EnsureSessionAppLockHeldAsync(lockConnection, cancellationToken);

        dbContext.ChangeTracker.Clear();

        var roleManager = scopedServices.GetRequiredService<RoleManager<ApplicationRole>>();
        var userManager = scopedServices.GetRequiredService<UserManager<ApplicationUser>>();

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            setStage("seeding Identity roles");
            await EnsureRolesAsync(roleManager);

            setStage("seeding bootstrap admin");
            await EnsureBootstrapAdminAsync(dbContext, roleManager, userManager, input, cancellationToken);

            setStage("seeding report reasons");
            await EnsureReportReasonsAsync(dbContext, input.ReportReasons, cancellationToken);

            await EnsureSessionAppLockHeldAsync(lockConnection, cancellationToken);

            setStage("committing seed transaction");
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch
            {
                // Transaction may already be rolled back by SQL Server; preserve the original exception.
            }

            throw;
        }
    }

    private static async Task EnsureRolesAsync(RoleManager<ApplicationRole> roleManager)
    {
        foreach (var roleName in Enum.GetNames<UserRole>())
        {
            var existingRole = await roleManager.FindByNameAsync(roleName);
            if (existingRole is not null)
            {
                continue;
            }

            var createResult = await roleManager.CreateAsync(new ApplicationRole { Name = roleName });
            if (!createResult.Succeeded)
            {
                throw new DatabaseSetupException(
                    "seeding Identity roles",
                    $"Identity rejected creation of role '{roleName}' ({FormatIdentityErrorCodes(createResult)}).");
            }
        }
    }

    private static async Task EnsureBootstrapAdminAsync(
        ApplicationDbContext dbContext,
        RoleManager<ApplicationRole> roleManager,
        UserManager<ApplicationUser> userManager,
        SetupInput input,
        CancellationToken cancellationToken)
    {
        var adminRoleName = nameof(UserRole.Admin);
        var normalizedAdminRole = roleManager.NormalizeKey(adminRoleName);

        var activeAdminIds = await (
            from user in dbContext.Users.AsNoTracking()
            join userRole in dbContext.UserRoles.AsNoTracking() on user.Id equals userRole.UserId
            join role in dbContext.Roles.AsNoTracking() on userRole.RoleId equals role.Id
            where role.NormalizedName == normalizedAdminRole
                  && !user.IsDeleted
                  && user.PhoneNumberConfirmed
                  && user.PasswordHash != null
                  && user.PasswordHash != ""
                  && user.PhoneNumber != null
                  && user.PhoneNumber != ""
            select user.Id
        ).Distinct().ToListAsync(cancellationToken);

        // Rerun with bootstrap inputs removed: allowed if an active confirmed admin already exists.
        if (input.BootstrapPhone is null)
        {
            if (activeAdminIds.Count > 0)
            {
                return;
            }

            throw new DatabaseSetupException(
                "seeding bootstrap admin",
                $"No active confirmed Admin account exists. Supply {BootstrapPhoneEnvVar}, {BootstrapNameEnvVar}, and {BootstrapPasswordEnvVar}.");
        }

        var normalizedPhone = userManager.NormalizeName(input.BootstrapPhone);
        var matchingUsers = await dbContext.Users
            .AsNoTracking()
            .Where(u =>
                u.PhoneNumber == input.BootstrapPhone ||
                u.UserName == input.BootstrapPhone ||
                u.NormalizedUserName == normalizedPhone)
            .ToListAsync(cancellationToken);

        if (matchingUsers.Count > 1)
        {
            throw new DatabaseSetupException(
                "seeding bootstrap admin",
                "Multiple existing accounts collide with the supplied bootstrap admin phone/username.");
        }

        if (matchingUsers.Count == 1)
        {
            var existing = matchingUsers[0];

            if (existing.IsDeleted)
            {
                throw new DatabaseSetupException(
                    "seeding bootstrap admin",
                    "Supplied bootstrap admin phone/username collides with a soft-deleted account; setup will not reactivate it.");
            }

            if (!string.Equals(existing.PhoneNumber, input.BootstrapPhone, StringComparison.Ordinal) ||
                !string.Equals(existing.UserName, input.BootstrapPhone, StringComparison.Ordinal))
            {
                throw new DatabaseSetupException(
                    "seeding bootstrap admin",
                    "Supplied bootstrap admin phone/username collides with an account whose phone and username do not match.");
            }

            if (!existing.PhoneNumberConfirmed || string.IsNullOrEmpty(existing.PasswordHash))
            {
                throw new DatabaseSetupException(
                    "seeding bootstrap admin",
                    "Supplied bootstrap admin account is unconfirmed or has no password; setup will not silently activate or reset it.");
            }

            if (!activeAdminIds.Contains(existing.Id))
            {
                throw new DatabaseSetupException(
                    "seeding bootstrap admin",
                    "Supplied bootstrap admin phone/username belongs to an existing non-Admin account; setup will not promote it.");
            }

            // Existing active confirmed Admin matches: preserve password hash, lockout, profile, and role memberships.
            return;
        }

        // No account matches the supplied bootstrap phone/username.
        if (activeAdminIds.Count > 0)
        {
            throw new DatabaseSetupException(
                "seeding bootstrap admin",
                $"An active confirmed Admin account already exists under a different identity. Remove {BootstrapPhoneEnvVar}, {BootstrapNameEnvVar}, and {BootstrapPasswordEnvVar} on rerun or supply the existing Admin phone.");
        }

        var missingForCreate = GetMissingBootstrapEnvVars(input);
        if (missingForCreate.Count > 0)
        {
            throw new DatabaseSetupException(
                "seeding bootstrap admin",
                "Missing required bootstrap admin environment variables: " + string.Join(", ", missingForCreate) + ".");
        }

        var adminUser = new ApplicationUser
        {
            UserName = input.BootstrapPhone,
            PhoneNumber = input.BootstrapPhone,
            PhoneNumberConfirmed = true,
            DisplayName = input.BootstrapName!,
            IsDeleted = false
        };

        var createResult = await userManager.CreateAsync(adminUser, input.BootstrapPassword!);
        if (!createResult.Succeeded)
        {
            throw new DatabaseSetupException(
                "creating bootstrap admin",
                $"Identity rejected bootstrap admin creation ({FormatIdentityErrorCodes(createResult)}).");
        }

        var addRoleResult = await userManager.AddToRoleAsync(adminUser, adminRoleName);
        if (!addRoleResult.Succeeded)
        {
            throw new DatabaseSetupException(
                "assigning bootstrap admin role",
                $"Identity rejected bootstrap admin role assignment ({FormatIdentityErrorCodes(addRoleResult)}).");
        }
    }

    private static async Task EnsureReportReasonsAsync(
        ApplicationDbContext dbContext,
        IReadOnlyList<ReportReasonSeed> desiredReasons,
        CancellationToken cancellationToken)
    {
        var existingReasons = await dbContext.ReportReasons
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var existingById = existingReasons.ToDictionary(r => r.Id);
        var toInsert = new List<ReportReasonSeed>();

        foreach (var desired in desiredReasons)
        {
            if (existingById.TryGetValue(desired.Id, out var existing))
            {
                if (!string.Equals(existing.NameAr, desired.NameAr, StringComparison.Ordinal) ||
                    !string.Equals(existing.NameEn, desired.NameEn, StringComparison.Ordinal))
                {
                    throw new DatabaseSetupException(
                        "seeding report reasons",
                        $"Report reason ID {desired.Id} conflicts with an existing database definition.");
                }

                continue;
            }

            var labelCollision = existingReasons.Any(existingReason =>
                string.Equals(existingReason.NameAr.Trim(), desired.NameAr, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(existingReason.NameEn.Trim(), desired.NameEn, StringComparison.OrdinalIgnoreCase));

            if (labelCollision)
            {
                throw new DatabaseSetupException(
                    "seeding report reasons",
                    $"Report reason ID {desired.Id} conflicts with an existing database label under a different ID.");
            }

            toInsert.Add(desired);
        }

        if (toInsert.Count == 0)
        {
            return;
        }

        // The transaction keeps the same non-pooled session for all explicit identity values.
        await dbContext.Database.ExecuteSqlRawAsync("SET IDENTITY_INSERT dbo.ReportReasons ON", cancellationToken);
        try
        {
            foreach (var reason in toInsert)
            {
                await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT dbo.ReportReasons (Id, NameAr, NameEn) VALUES ({reason.Id}, {reason.NameAr}, {reason.NameEn})",
                    cancellationToken);
            }
        }
        finally
        {
            await dbContext.Database.ExecuteSqlRawAsync("SET IDENTITY_INSERT dbo.ReportReasons OFF", CancellationToken.None);
        }
    }

    private static string FormatIdentityErrorCodes(IdentityResult result)
    {
        var codes = result.Errors
            .Select(error => error.Code)
            .Where(code => !string.IsNullOrWhiteSpace(code) && code.All(ch => char.IsLetterOrDigit(ch) || ch == '_'))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return codes.Count > 0 ? string.Join(", ", codes) : "IdentityError";
    }

    internal static SqlException? FindSqlException(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlEx)
            {
                return sqlEx;
            }
        }

        return null;
    }

    private enum MigrationPlan
    {
        ApplyMigrations,
        SkipMigrations
    }

    internal readonly record struct TableIdentifier(string Schema, string Table)
    {
        public bool Equals(TableIdentifier other) =>
            string.Equals(Schema, other.Schema, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Table, other.Table, StringComparison.OrdinalIgnoreCase);

        public override int GetHashCode() =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(Schema),
                StringComparer.OrdinalIgnoreCase.GetHashCode(Table));
    }

    internal sealed record MigrationHistorySnapshot(
        bool TableExists,
        IReadOnlyList<string> AppliedMigrations);

    private sealed record TableRowCount(string Schema, string Table, long RowCount);

    private sealed record ReportReasonSeed(int Id, string NameAr, string NameEn);

    private sealed record SetupInput(
        string Server,
        string MigratorPassword,
        bool TrustServerCertificate,
        string? BootstrapPhone,
        string? BootstrapName,
        string? BootstrapPassword,
        IReadOnlyList<ReportReasonSeed> ReportReasons);

    private sealed class DatabaseSetupException : Exception
    {
        public DatabaseSetupException(string stage, string sanitizedMessage)
            : base(sanitizedMessage)
        {
            Stage = stage;
            SanitizedMessage = sanitizedMessage;
        }

        public string Stage { get; }
        public string SanitizedMessage { get; }
    }
}
