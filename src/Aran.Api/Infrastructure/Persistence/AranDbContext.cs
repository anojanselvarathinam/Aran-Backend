using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Infrastructure.Persistence;

public class AranDbContext : DbContext
{
    public AranDbContext(
        DbContextOptions<AranDbContext> options)
        : base(options)
    {
    }
}