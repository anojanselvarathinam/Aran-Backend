using System.ComponentModel.DataAnnotations;

namespace Aran.Api.DTOs.Authentication;

/// <summary>Request an email OTP for the supplied email address.</summary>
public sealed class EmailOtpRequest
{
    private string _email = string.Empty;

    [Required]
    [EmailAddress]
    [StringLength(254)]
    public string Email
    {
        get => _email;
        init => _email = value?.Trim() ?? string.Empty;
    }
}

/// <summary>Generic response that does not reveal whether an account exists.</summary>
public sealed record EmailOtpRequestResponse(string Message);
