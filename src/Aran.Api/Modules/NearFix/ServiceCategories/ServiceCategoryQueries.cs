using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Modules.NearFix.ServiceCategories;

internal static class ServiceCategoryQueries
{
    public static IQueryable<ServiceCategory> Active(AranDbContext dbContext) =>
        dbContext.ServiceCategories.AsNoTracking().Where(category => category.IsActive);

    public static Task<bool> IsActiveAsync(
        AranDbContext dbContext, Guid categoryId, CancellationToken cancellationToken) =>
        Active(dbContext).AnyAsync(category => category.Id == categoryId, cancellationToken);
}
