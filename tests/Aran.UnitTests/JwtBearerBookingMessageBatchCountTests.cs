using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aran.UnitTests;

public sealed partial class JwtBearerValidationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BookingMessageBatchCount_ReturnsOnlyAccessibleTotalsInRequestOrder(bool forProvider)
    {
        var booking = CreateBooking();
        var empty = CreateBooking();
        var other = CreateBooking();
        if (forProvider)
            empty.ProviderId = booking.ProviderId;
        else
            empty.CustomerId = booking.CustomerId;

        BookingChatMessage[] messages =
        [
            new(Guid.NewGuid(), booking.Id, booking.ProviderId, "Provider message", DateTimeOffset.UnixEpoch),
            new(Guid.NewGuid(), booking.Id, booking.CustomerId, "Customer message", DateTimeOffset.UnixEpoch),
            new(Guid.NewGuid(), other.Id, other.CustomerId, "Unrelated message", DateTimeOffset.UnixEpoch)
        ];

        await using var host = await CreateTestHostAsync(new RecordingLookup(HistoryActor(booking, forProvider)),
            booking, mapBookingMessageHistory: true);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
            db.AddRange(empty, other);
            db.AddRange(messages);
            await db.SaveChangesAsync();
        }

        var token = CreateToken();
        var missing = Guid.NewGuid();
        using var response = await PostBatchCountsAsync(host, token,
            JsonContent.Create(new { bookingIds = new[] { empty.Id, other.Id, booking.Id, missing } }));
        await AssertBatchCountsAsync(response, (empty.Id, 0), (booking.Id, 2));

        foreach (var id in new[] { other.Id, missing })
        {
            using var hidden = await PostBatchCountsAsync(host, token, JsonContent.Create(new { bookingIds = new[] { id } }));
            await AssertBatchCountsAsync(hidden);
        }

        foreach (var original in new[] { booking, empty, other })
            await AssertSummaryBookingUnchangedAsync(host, original);
        await using var verification = host.Services.CreateAsyncScope();
        var reader = verification.ServiceProvider.GetRequiredService<AranDbContext>();
        var saved = await reader.Set<BookingChatMessage>().AsNoTracking().ToListAsync();
        Assert.Equal(messages.OrderBy(message => message.Id), saved.OrderBy(message => message.Id));
    }

    [Fact]
    public async Task BookingMessageBatchCount_RejectsInvalidBatchesAndAcceptsFiftyIds()
    {
        var booking = CreateBooking();
        await using var host = await CreateTestHostAsync(new RecordingLookup(HistoryActor(booking, false)),
            booking, mapBookingMessageHistory: true);
        var existing = await SeedExistingMessageAsync(host, booking);
        var token = CreateToken();
        var ids = Enumerable.Range(0, 49).Select(_ => Guid.NewGuid()).Append(booking.Id).ToArray();
        using var maximum = await PostBatchCountsAsync(host, token, JsonContent.Create(new { bookingIds = ids }));
        await AssertBatchCountsAsync(maximum, (booking.Id, 1));

        string[] invalid =
        [
            "{}", "{", """{"bookingIds":null}""", """{"bookingIds":[]}""", """{"bookingIds":""}""",
            """{"bookingIds":[""]}""", """{"bookingIds":["not-a-guid"]}""", """{"bookingIds":[null]}""",
            JsonSerializer.Serialize(new { bookingIds = new[] { Guid.Empty } }),
            JsonSerializer.Serialize(new { bookingIds = new[] { booking.Id, booking.Id } }),
            JsonSerializer.Serialize(new { bookingIds = ids.Append(Guid.NewGuid()) })
        ];
        foreach (var body in invalid)
        {
            using var response = await PostBatchCountsAsync(host, token, new StringContent(body, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Empty(await response.Content.ReadAsStringAsync());
        }

        using var missing = await PostBatchCountsAsync(host, token, null);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.True(missing.Headers.CacheControl?.NoStore);
        Assert.Empty(await missing.Content.ReadAsStringAsync());
        await AssertChatStateUnchangedAsync(host, booking, existing);
    }

    [Fact]
    public async Task BookingMessageBatchCount_RequiresBearerAndUsesMappedRole()
    {
        var booking = CreateBooking();
        var wrongRole = new BookingActor(booking.CustomerId, BookingActorRole.Provider);
        await using var host = await CreateTestHostAsync(new RecordingLookup(wrongRole), booking, mapBookingMessageHistory: true);
        var existing = await SeedExistingMessageAsync(host, booking);

        foreach (var token in new[] { null, "invalid-token" })
        {
            using var challenge = await PostBatchCountsAsync(host, token, JsonContent.Create(new { bookingIds = new[] { booking.Id } }));
            Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
            Assert.Equal("Bearer", Assert.Single(challenge.Headers.WwwAuthenticate).Scheme);
            Assert.True(challenge.Headers.CacheControl?.NoStore);
        }

        using var hidden = await PostBatchCountsAsync(host, CreateToken(role: "Customer"),
            JsonContent.Create(new { bookingIds = new[] { booking.Id } }));
        await AssertBatchCountsAsync(hidden);
        await AssertChatStateUnchangedAsync(host, booking, existing);
    }

    private static async Task AssertBatchCountsAsync(HttpResponseMessage response, params (Guid Id, int Count)[] expected)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var field = Assert.Single(json.RootElement.EnumerateObject());
        Assert.Equal("counts", field.Name);
        var rows = field.Value.EnumerateArray().ToArray();
        Assert.Equal(expected.Length, rows.Length);
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            Assert.Equal(new[] { "bookingId", "count" }, row.EnumerateObject().Select(property => property.Name).Order());
            Assert.Equal(expected[index].Id, row.GetProperty("bookingId").GetGuid());
            Assert.Equal(expected[index].Count, row.GetProperty("count").GetInt32());
        }
    }

    private static async Task<HttpResponseMessage> PostBatchCountsAsync(WebApplication host, string? token, HttpContent? content)
    {
        using var client = host.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/nearfix/bookings/messages/counts") { Content = content };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }
}
