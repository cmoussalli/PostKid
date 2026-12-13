using System.Diagnostics;
using System.Net;
using System.Net.Security;
using PostKid.Core.Models;

namespace PostKid.Core.Http;

public sealed record ExecutorOptions(bool FollowRedirects = true, bool VerifySsl = true, int TimeoutSeconds = 30)
{
    public static ExecutorOptions From(AppSettings s) => new(s.FollowRedirects, s.VerifySsl, s.RequestTimeoutSeconds);
}

/// <summary>Sends requests and captures everything the UI needs. One instance per option set; thread safe.</summary>
public sealed class RequestExecutor : IDisposable
{
    private readonly HttpClient _client;
    public ExecutorOptions Options { get; }

    public RequestExecutor(ExecutorOptions options, HttpMessageHandler? handler = null)
    {
        Options = options;
        handler ??= CreateHandler(options);
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private static SocketsHttpHandler CreateHandler(ExecutorOptions options)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = options.FollowRedirects,
            MaxAutomaticRedirections = 10,
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(Math.Max(5, options.TimeoutSeconds == 0 ? 30 : options.TimeoutSeconds)),
        };
        if (!options.VerifySsl)
        {
            handler.SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = static (_, _, _, _) => true,
            };
        }
        return handler;
    }

    public async Task<ResponseResult> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        var requestHeaders = RequestFactory.DescribeHeaders(request);
        var resolvedUrl = request.RequestUri?.ToString();
        var resolvedMethod = request.Method.Method;

        using var timeoutCts = Options.TimeoutSeconds > 0 ? new CancellationTokenSource(TimeSpan.FromSeconds(Options.TimeoutSeconds)) : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        var sw = Stopwatch.StartNew();
        try
        {
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(linked.Token).ConfigureAwait(false);
            sw.Stop();

            var headers = new List<KeyValueEntry>();
            foreach (var h in response.Headers)
                foreach (var v in h.Value)
                    headers.Add(new KeyValueEntry(h.Key, v));
            foreach (var h in response.Content.Headers)
                foreach (var v in h.Value)
                    headers.Add(new KeyValueEntry(h.Key, v));

            return new ResponseResult
            {
                StatusCode = (int)response.StatusCode,
                ReasonPhrase = response.ReasonPhrase,
                HttpVersion = response.Version.ToString(),
                Elapsed = sw.Elapsed,
                Headers = headers,
                Body = body,
                ContentType = response.Content.Headers.ContentType?.MediaType,
                Charset = response.Content.Headers.ContentType?.CharSet,
                ResolvedUrl = response.RequestMessage?.RequestUri?.ToString() ?? resolvedUrl,
                ResolvedMethod = resolvedMethod,
                RequestHeaders = requestHeaders,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Failure("Request cancelled.", sw, resolvedUrl, resolvedMethod, requestHeaders, cancelled: true);
        }
        catch (OperationCanceledException)
        {
            return Failure($"Request timed out after {Options.TimeoutSeconds}s.", sw, resolvedUrl, resolvedMethod, requestHeaders);
        }
        catch (HttpRequestException ex)
        {
            return Failure(Describe(ex), sw, resolvedUrl, resolvedMethod, requestHeaders);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
        {
            return Failure(ex.Message, sw, resolvedUrl, resolvedMethod, requestHeaders);
        }
    }

    private static ResponseResult Failure(string error, Stopwatch sw, string? url, string method, IReadOnlyList<KeyValueEntry> headers, bool cancelled = false) => new()
    {
        Error = error,
        Cancelled = cancelled,
        Elapsed = sw.Elapsed,
        ResolvedUrl = url,
        ResolvedMethod = method,
        RequestHeaders = headers,
    };

    private static string Describe(HttpRequestException ex)
    {
        var inner = ex.InnerException?.Message;
        return inner is null || ex.Message.Contains(inner, StringComparison.Ordinal) ? ex.Message : $"{ex.Message} ({inner})";
    }

    public void Dispose() => _client.Dispose();
}
