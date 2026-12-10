using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Aran.Api.Services;

namespace Aran.Api.Infrastructure;

public sealed class SupabasePrivateNicStorage(HttpClient http, IConfiguration configuration) : IPrivateNicStorage
{
    private const string Bucket = "provider-nic-private";

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var origin = configuration["ProviderIdentity:Storage:Url"];
        var secret = configuration["ProviderIdentity:Storage:SecretKey"];
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
            !string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(secret))
            throw new PrivateNicStorageUnavailableException();

        // Only the project origin is used: a configured REST path such as "/rest/v1/" (the
        // usual Supabase project URL copy) must not disable storage, so it is ignored here.
        var projectOrigin = new Uri(uri.GetLeftPart(UriPartial.Authority) + "/");
        var request = new HttpRequestMessage(method, new Uri(projectOrigin, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        request.Headers.TryAddWithoutValidation("apikey", secret);
        return request;
    }

    private static string ObjectPath(string key)
    {
        if (key.Length != 64 || key.Any(c => !Uri.IsHexDigit(c)))
            throw new PrivateNicStorageUnavailableException();
        return $"/storage/v1/object/{Bucket}/{key}";
    }

    private async Task VerifyPrivateBucketAsync(CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, $"/storage/v1/bucket/{Bucket}");
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new PrivateNicStorageUnavailableException();
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!document.RootElement.TryGetProperty("public", out var value) || value.ValueKind != JsonValueKind.False)
            throw new PrivateNicStorageUnavailableException();
    }

    public async Task PutAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken ct)
    {
        await VerifyPrivateBucketAsync(ct);
        using var request = Request(HttpMethod.Post, ObjectPath(key));
        request.Content = new ByteArrayContent(content.ToArray());
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        request.Headers.TryAddWithoutValidation("x-upsert", "false");
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new PrivateNicStorageUnavailableException();
    }

    public async Task<Stream> OpenReadAsync(string key, CancellationToken ct)
    {
        await VerifyPrivateBucketAsync(ct);
        using var request = Request(HttpMethod.Get, ObjectPath(key).Replace("/object/", "/object/authenticated/"));
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new PrivateNicStorageUnavailableException();
        return new MemoryStream(await response.Content.ReadAsByteArrayAsync(ct), writable: false);
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        await VerifyPrivateBucketAsync(ct);
        using var request = Request(HttpMethod.Delete, $"/storage/v1/object/{Bucket}");
        _ = ObjectPath(key);
        request.Content = JsonContent.Create(new { prefixes = new[] { key } });
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
            throw new PrivateNicStorageUnavailableException();
    }
}
