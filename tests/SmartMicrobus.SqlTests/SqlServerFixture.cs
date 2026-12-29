using Microsoft.Data.SqlClient;
using System.Diagnostics;
using Xunit;

namespace SmartMicrobus.SqlTests;

// One disposable server per test collection. Never accept a connection string from the host.
[CollectionDefinition(nameof(SqlServerFixture))]
public sealed class SqlCollection : ICollectionFixture<SqlServerFixture> { }

public sealed class SqlServerFixture : IAsyncLifetime
{
    private readonly string _password = $"Sql!9{Guid.NewGuid():N}";
    private string? _container;
    private string _server = null!;

    public string NewDatabase() => new SqlConnectionStringBuilder
    {
        DataSource = _server,
        InitialCatalog = $"Test_{Guid.NewGuid():N}",
        UserID = "sa",
        Password = _password,
        TrustServerCertificate = true,
        MultipleActiveResultSets = true
    }.ConnectionString;

    public async Task InitializeAsync()
    {
        _container = await DockerAsync("run", "--rm", "-d", "-p", "127.0.0.1::1433",
            "-e", "ACCEPT_EULA=Y", "-e", "MSSQL_SA_PASSWORD", "mcr.microsoft.com/mssql/server:2022-latest");
        var port = await DockerAsync("port", _container, "1433/tcp");
        _server = "127.0.0.1," + int.Parse(port.Split(':').Last());
        var connection = new SqlConnectionStringBuilder(NewDatabase())
        {
            InitialCatalog = "master", ConnectTimeout = 3, Pooling = false
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (true)
        {
            await using var sql = new SqlConnection(connection.ConnectionString);
            try { await sql.OpenAsync(timeout.Token); return; }
            catch (SqlException) when (!timeout.IsCancellationRequested) { await Task.Delay(1000, timeout.Token); }
        }
    }

    public async Task DisposeAsync()
    {
        if (!string.IsNullOrWhiteSpace(_container))
            await DockerAsync("rm", "-f", _container);
    }

    private async Task<string> DockerAsync(params string[] args)
    {
        var start = new ProcessStartInfo("docker")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (args[0] == "run") start.Environment["MSSQL_SA_PASSWORD"] = _password;
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException($"Docker {args[0]} failed: {await error}");
        return (await output).Trim();
    }
}
