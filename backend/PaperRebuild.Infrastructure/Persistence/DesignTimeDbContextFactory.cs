using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace PaperRebuild.Infrastructure.Persistence;

public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<PaperRebuildDbContext>
{
    public PaperRebuildDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Default");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            var host = Environment.GetEnvironmentVariable("POSTGRES_HOST") ?? "localhost";
            var port = Environment.GetEnvironmentVariable("POSTGRES_PORT") ?? "5432";
            var db = Environment.GetEnvironmentVariable("POSTGRES_DB") ?? "paperrebuild";
            var user = Environment.GetEnvironmentVariable("POSTGRES_USER") ?? "paperrebuild_app";
            var password = Environment.GetEnvironmentVariable("POSTGRES_PASSWORD") ?? string.Empty;
            connectionString = $"Host={host};Port={port};Database={db};Username={user};Password={password}";
        }

        var optionsBuilder = new DbContextOptionsBuilder<PaperRebuildDbContext>();
        optionsBuilder.UseNpgsql(connectionString, npgsql =>
            npgsql.MigrationsAssembly(typeof(PaperRebuildDbContext).Assembly.FullName));

        return new PaperRebuildDbContext(optionsBuilder.Options);
    }
}
