using System.Text;
using PostKid.Core.Models;

namespace PostKid.Core.Http;

public sealed class ResponseResult
{
    public int? StatusCode { get; init; }
    public string? ReasonPhrase { get; init; }
    public string? HttpVersion { get; init; }
    public TimeSpan Elapsed { get; init; }
    public IReadOnlyList<KeyValueEntry> Headers { get; init; } = [];
    public byte[] Body { get; init; } = [];
    public string? ContentType { get; init; }
    public string? Charset { get; init; }
    public string? Error { get; init; }
    public bool Cancelled { get; init; }

    /// <summary>What was actually sent, after variables were resolved.</summary>
    public string? ResolvedUrl { get; init; }
    public string? ResolvedMethod { get; init; }
    public IReadOnlyList<KeyValueEntry> RequestHeaders { get; init; } = [];

    public bool IsSuccess => Error is null && StatusCode is not null;
    public long SizeBytes => Body.LongLength;

    public bool IsJson => ContentType is { } ct &&
        (ct.Contains("json", StringComparison.OrdinalIgnoreCase));

    public bool IsXml => ContentType is { } ct &&
        (ct.Contains("xml", StringComparison.OrdinalIgnoreCase));

    public bool IsHtml => ContentType is { } ct && ct.Contains("html", StringComparison.OrdinalIgnoreCase);

    public bool LooksLikeText
    {
        get
        {
            if (ContentType is null)
                return !ContainsBinaryBytes();
            var ct = ContentType.ToLowerInvariant();
            return ct.StartsWith("text/", StringComparison.Ordinal) || ct.Contains("json") || ct.Contains("xml")
                || ct.Contains("javascript") || ct.Contains("x-www-form-urlencoded") || ct.Contains("graphql")
                || ct.Contains("yaml") || ct.Contains("csv");
        }
    }

    public string GetText()
    {
        if (Body.Length == 0)
            return "";
        Encoding encoding = Encoding.UTF8;
        if (!string.IsNullOrWhiteSpace(Charset))
        {
            try { encoding = Encoding.GetEncoding(Charset.Trim('"')); }
            catch (ArgumentException) { }
        }
        return encoding.GetString(Body);
    }

    private bool ContainsBinaryBytes()
    {
        var n = Math.Min(Body.Length, 1024);
        for (var i = 0; i < n; i++)
        {
            if (Body[i] == 0)
                return true;
        }
        return false;
    }

    public static ResponseResult FromHistory(HistoryEntry h)
    {
        var rawContentType = h.ResponseHeaders.FirstOrDefault(x => x.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value;
        System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(rawContentType, out var mediaType);
        return new ResponseResult
        {
            StatusCode = h.StatusCode,
            ReasonPhrase = h.ReasonPhrase,
            Elapsed = TimeSpan.FromMilliseconds(h.DurationMs),
            Headers = h.ResponseHeaders,
            Body = h.ResponseBody ?? [],
            ContentType = mediaType?.MediaType ?? rawContentType,
            Charset = mediaType?.CharSet,
            Error = h.Error,
            ResolvedUrl = h.Url,
            ResolvedMethod = h.Method,
            IsFromHistory = true,
            Truncated = h.ResponseTruncated,
        };
    }

    public bool IsFromHistory { get; init; }
    public bool Truncated { get; init; }
}
