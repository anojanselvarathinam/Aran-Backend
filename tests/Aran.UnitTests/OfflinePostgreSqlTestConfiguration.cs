using System.Data.Common;
using Aran.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Aran.UnitTests;

internal static class OfflinePostgreSqlTestConfiguration
{
    internal const string FakeConnectionString = "Host=unused.invalid;Database=Unused";

    public static void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:DefaultConnection", FakeConnectionString);

        builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<PostgreSqlAranDbContext>(options =>
                options.AddInterceptors(new BlockDatabaseConnection())));
    }

    private sealed class BlockDatabaseConnection : DbConnectionInterceptor
    {
        public override InterceptionResult ConnectionOpening(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
            => throw new InvalidOperationException("Offline startup tests cannot open a database connection.");

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Offline startup tests cannot open a database connection.");
    }
}
