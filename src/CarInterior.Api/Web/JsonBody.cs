using System.Text.Json;
using System.Text.Json.Serialization;

namespace CarInterior.Api.Web;

/// <summary>
/// Reads a JSON body regardless of Content-Type. The storefront posts <c>text/plain</c> JSON (and <c>sendBeacon</c> can only send
/// that without a CORS preflight), so model binding by content type is not used. The body size is capped.
/// </summary>
public static class JsonBody
{
    public static readonly JsonSerializerOptions Options = new()
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        AllowTrailingCommas = false,
        MaxDepth = 8,
    };

    public readonly record struct Result<T>(T? Value, int Status, string Error) where T : class
    {
        public bool Ok => Value != null;
    }

    public static async Task<Result<T>> ReadAsync<T>(HttpRequest request, int maxBytes, CancellationToken ct) where T : class
    {
        if (request.ContentLength > maxBytes) return new(null, 413, "request_too_large");

        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while ((n = await request.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (ms.Length + n > maxBytes) return new(null, 413, "request_too_large");
            ms.Write(buffer, 0, n);
        }
        if (ms.Length == 0) return new(null, 400, "invalid_request");

        try
        {
            var value = JsonSerializer.Deserialize<T>(ms.GetBuffer().AsSpan(0, (int)ms.Length), Options);
            return value == null ? new(null, 400, "invalid_request") : new(value, 200, "");
        }
        catch (JsonException)
        {
            return new(null, 400, "invalid_request");
        }
    }
}
