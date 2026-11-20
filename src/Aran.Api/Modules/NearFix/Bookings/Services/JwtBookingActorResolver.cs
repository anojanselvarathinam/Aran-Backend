using Aran.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace Aran.Api.Modules.NearFix.Bookings.Services;

internal sealed class JwtBookingActorResolver(BookingActorResolver resolver)
{
    public async Task<BookingActor?> ResolveAsync(HttpContext context)
    {
        var result = await context.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme);
        if (!result.Succeeded ||
            result.Properties?.GetParameter<ValidatedJwtIdentity>(nameof(ValidatedJwtIdentity)) is not { } identity)
            return null;

        return await resolver.ResolveAsync(identity.Issuer, identity.Subject, context.RequestAborted);
    }
}
