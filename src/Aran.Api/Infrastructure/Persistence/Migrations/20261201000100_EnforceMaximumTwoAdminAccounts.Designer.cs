using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Aran.Api.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AranDbContext))]
[Migration("20261201000100_EnforceMaximumTwoAdminAccounts")]
partial class EnforceMaximumTwoAdminAccounts
{
}
