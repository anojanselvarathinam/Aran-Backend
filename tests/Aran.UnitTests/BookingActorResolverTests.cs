using Aran.Api.Modules.NearFix.Bookings.Services;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingActorResolverTests
{
    private const string Issuer = "https://issuer.example";
    private const string Subject = "account-123";

    [Fact]
    public async Task ResolveAsync_UsesInternalParticipantIdsForBothRoles()
    {
        var guidSubject = Guid.NewGuid().ToString();
        var customer = new BookingActor(Guid.NewGuid(), BookingActorRole.Customer);
        var provider = new BookingActor(Guid.NewGuid(), BookingActorRole.Provider);
        var lookup = new FakeLookup
        {
            Mappings =
            {
                [(Issuer, guidSubject)] = [customer],
                [(Issuer, Subject)] = [provider]
            }
        };
        var resolver = new BookingActorResolver(lookup);

        Assert.Equal(customer, await resolver.ResolveAsync(Issuer, guidSubject));
        Assert.Equal(provider, await resolver.ResolveAsync(Issuer, Subject));
    }

    [Theory]
    [InlineData(null, Subject)]
    [InlineData("", Subject)]
    [InlineData(" ", Subject)]
    [InlineData(Issuer, null)]
    [InlineData(Issuer, "")]
    [InlineData(Issuer, " ")]
    public async Task ResolveAsync_RejectsMissingIdentityWithoutCallingLookup(string? issuer, string? subject)
    {
        var lookup = new FakeLookup();
        var resolver = new BookingActorResolver(lookup);

        Assert.Null(await resolver.ResolveAsync(issuer, subject));
        Assert.Equal(0, lookup.CallCount);
    }

    [Fact]
    public async Task ResolveAsync_RejectsUnmappedGuidSubject()
    {
        var resolver = new BookingActorResolver(new FakeLookup());

        Assert.Null(await resolver.ResolveAsync(Issuer, Guid.NewGuid().ToString()));
    }

    [Fact]
    public async Task ResolveAsync_LooksUpTheExactIssuerAndSubjectPair()
    {
        const string otherIssuer = "https://another.example";
        var customer = new BookingActor(Guid.NewGuid(), BookingActorRole.Customer);
        var provider = new BookingActor(Guid.NewGuid(), BookingActorRole.Provider);
        var lookup = new FakeLookup
        {
            Mappings =
            {
                [(Issuer, Subject)] = [customer],
                [(otherIssuer, Subject)] = [provider]
            }
        };
        var resolver = new BookingActorResolver(lookup);

        Assert.Equal(customer, await resolver.ResolveAsync(Issuer, Subject));
        Assert.Equal(provider, await resolver.ResolveAsync(otherIssuer, Subject));
        Assert.Null(await resolver.ResolveAsync("https://unknown.example", Subject));
    }

    [Fact]
    public async Task ResolveAsync_RejectsEmptyInternalId()
    {
        var resolver = WithMappings(new BookingActor(Guid.Empty, BookingActorRole.Customer));

        Assert.Null(await resolver.ResolveAsync(Issuer, Subject));
    }

    [Fact]
    public async Task ResolveAsync_RejectsUnsupportedRole()
    {
        var resolver = WithMappings(new BookingActor(Guid.NewGuid(), (BookingActorRole)99));

        Assert.Null(await resolver.ResolveAsync(Issuer, Subject));
    }

    [Fact]
    public async Task ResolveAsync_RejectsConflictingRolesAndDuplicateMappings()
    {
        var customer = new BookingActor(Guid.NewGuid(), BookingActorRole.Customer);
        var provider = customer with { Role = BookingActorRole.Provider };

        Assert.Null(await WithMappings(customer, provider).ResolveAsync(Issuer, Subject));
        Assert.Null(await WithMappings(customer, customer).ResolveAsync(Issuer, Subject));
    }

    private static BookingActorResolver WithMappings(params BookingActor[] actors) =>
        new(new FakeLookup { Mappings = { [(Issuer, Subject)] = actors } });

    private sealed class FakeLookup : IBookingActorLookup
    {
        public Dictionary<(string Issuer, string Subject), IReadOnlyList<BookingActor>> Mappings { get; } = new();
        public int CallCount { get; private set; }

        public Task<IReadOnlyList<BookingActor>> FindAuthorizedActorsAsync(
            string issuer, string subject, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(Mappings.TryGetValue((issuer, subject), out var actors) ? actors : []);
        }
    }
}
