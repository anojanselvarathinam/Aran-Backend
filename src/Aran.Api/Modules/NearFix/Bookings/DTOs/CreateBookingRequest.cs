using System;
using System.ComponentModel.DataAnnotations;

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
    public DateTimeOffset? RequestedAt { get; init; }
}
