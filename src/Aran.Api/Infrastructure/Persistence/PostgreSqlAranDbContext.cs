using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Infrastructure.Persistence;

internal sealed class PostgreSqlAranDbContext(DbContextOptions<PostgreSqlAranDbContext> options)
    : AranDbContext(options)
{
}
