using System;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aran.Api.Modules.NearFix.Bookings.DTOs;

public sealed class CreateBookingRequest
{
    [Required]
    public Guid? ProviderId { get; init; }

    [Required]
    public Guid? CategoryId { get; init; }

    [Required]
    public string? ServiceName { get; init; }

    [Required]
    public string? ServiceAreaKey { get; init; }

    [Required]
    [JsonConverter(typeof(ExplicitOffsetTimestampConverter))]
    public DateTimeOffset? RequestedAt { get; init; }
}

internal sealed class ExplicitOffsetTimestampConverter : JsonConverter<DateTimeOffset?>
{
    public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && reader.GetString() is { } timestamp)
        {
            var separator = timestamp.IndexOf('T');
            if (separator >= 0
                && (timestamp.EndsWith('Z') || timestamp.AsSpan(separator + 1).IndexOfAny('+', '-') >= 0)
                && reader.TryGetDateTimeOffset(out var value))
                return value;
        }

        throw new JsonException("RequestedAt requires a timestamp with an explicit UTC offset.");
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value!.Value);
}
