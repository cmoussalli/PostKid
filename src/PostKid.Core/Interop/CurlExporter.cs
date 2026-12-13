using System.Text;
using PostKid.Core.Http;
using PostKid.Core.Models;

namespace PostKid.Core.Interop;

public static class CurlExporter
{
    /// <summary>Builds a POSIX-shell cURL command for the request with variables resolved.</summary>
    public static string ToCurl(RequestDefinition definition, VariableResolver variables, AuthConfig? inheritedAuth = null)
    {
        using var message = RequestFactory.Build(definition, variables, inheritedAuth, addDefaultHeaders: false);
        var sb = new StringBuilder("curl");
        if (message.Method != HttpMethod.Get)
            sb.Append(" -X ").Append(message.Method.Method);
        sb.Append(' ').Append(Quote(message.RequestUri!.ToString()));

        foreach (var h in message.Headers)
            sb.Append(" \\\n  -H ").Append(Quote($"{h.Key}: {string.Join(", ", h.Value)}"));

        var body = definition.Body;
        switch (body.Mode)
        {
            case BodyMode.FormData:
                foreach (var f in body.FormData.Where(f => f.Enabled && !string.IsNullOrWhiteSpace(f.Key)))
                {
                    var value = variables.Resolve(f.Value);
                    sb.Append(" \\\n  -F ").Append(Quote($"{variables.Resolve(f.Key)}={(f.IsFile ? "@" + value : value)}"));
                }
                break;
            case BodyMode.Binary when !string.IsNullOrWhiteSpace(body.BinaryFilePath):
                AppendContentHeaders(sb, message);
                sb.Append(" \\\n  --data-binary ").Append(Quote("@" + variables.Resolve(body.BinaryFilePath)));
                break;
            default:
                AppendContentHeaders(sb, message);
                if (message.Content is not null)
                {
                    var text = message.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    if (text.Length > 0)
                        sb.Append(" \\\n  --data-raw ").Append(Quote(text));
                }
                break;
        }
        return sb.ToString();
    }

    private static void AppendContentHeaders(StringBuilder sb, HttpRequestMessage message)
    {
        if (message.Content is null)
            return;
        foreach (var h in message.Content.Headers.Where(h => !h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)))
            sb.Append(" \\\n  -H ").Append(Quote($"{h.Key}: {string.Join(", ", h.Value)}"));
    }

    private static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";
}
