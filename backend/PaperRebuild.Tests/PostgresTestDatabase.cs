using Microsoft.EntityFrameworkCore;
using Npgsql;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Tests;

public sealed class PostgresTestDatabase : IAsyncLifetime
{
    private string _adminConnectionString = string.Empty;
    private string _testDbName = string.Empty;

    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        var baseConn = ResolveBaseConnectionString();
        var builder = new NpgsqlConnectionStringBuilder(baseConn);
        _testDbName = $"paperrebuild_test_{Guid.NewGuid():N}";

        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConn) { Database = "postgres" };
        _adminConnectionString = adminBuilder.ConnectionString;

        await using var adminConn = new NpgsqlConnection(_adminConnectionString);
        await adminConn.OpenAsync();
        await using var cmd = adminConn.CreateCommand();
        cmd.CommandText = $"CREATE DATABASE \"{_testDbName}\";";
        await cmd.ExecuteNonQueryAsync();

        builder.Database = _testDbName;
        ConnectionString = builder.ConnectionString;

        await using var db = CreateDbContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_adminConnectionString) || string.IsNullOrWhiteSpace(_testDbName))
        {
            return;
        }

        NpgsqlConnection.ClearAllPools();
        await using var adminConn = new NpgsqlConnection(_adminConnectionString);
        await adminConn.OpenAsync();

        await using (var terminateCmd = adminConn.CreateCommand())
        {
            terminateCmd.CommandText =
                $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{_testDbName}' AND pid <> pg_backend_pid();";
            await terminateCmd.ExecuteNonQueryAsync();
        }

        await using (var dropCmd = adminConn.CreateCommand())
        {
            dropCmd.CommandText = $"DROP DATABASE IF EXISTS \"{_testDbName}\";";
            await dropCmd.ExecuteNonQueryAsync();
        }
    }

    public PaperRebuildDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<PaperRebuildDbContext>()
            .UseNpgsql(ConnectionString, npgsql =>
                npgsql.MigrationsAssembly(typeof(PaperRebuildDbContext).Assembly.FullName))
            .Options;

        return new PaperRebuildDbContext(options);
    }

    private static string ResolveBaseConnectionString()
    {
        var fromEnv = Environment.GetEnvironmentVariable("PAPERREBUILD_TEST_DB");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return fromEnv;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var envFile = Path.Combine(dir.FullName, ".env");
            if (File.Exists(envFile))
            {
                var values = File.ReadAllLines(envFile)
                    .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#') && l.Contains('='))
                    .Select(l => l.Split('=', 2))
                    .ToDictionary(p => p[0].Trim(), p => p[1].Trim());

                var port = values.GetValueOrDefault("POSTGRES_PORT", "5432");
                var db = values.GetValueOrDefault("POSTGRES_DB", "paperrebuild");
                var user = values.GetValueOrDefault("POSTGRES_USER", "paperrebuild_app");
                var pass = values.GetValueOrDefault("POSTGRES_PASSWORD", "");
                return $"Host=localhost;Port={port};Database={db};Username={user};Password={pass}";
            }
            dir = dir.Parent;
        }

        throw new InvalidOperationException("No PostgreSQL test connection string found in PAPERREBUILD_TEST_DB or .env.");
    }
}
