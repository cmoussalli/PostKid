using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace PostKid.Core.Text;

public static class BodyFormatter
{
    private static readonly JsonWriterOptions IndentedWriter = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Pretty-prints JSON. Returns null when <paramref name="text"/> is not valid JSON.</summary>
    public static string? TryFormatJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, IndentedWriter))
                doc.WriteTo(writer);
            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? TryFormatXml(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            var doc = XDocument.Parse(text, LoadOptions.None);
            var settings = new XmlWriterSettings { Indent = true, IndentChars = "  ", OmitXmlDeclaration = doc.Declaration is null };
            var sb = new StringBuilder();
            using (var writer = XmlWriter.Create(sb, settings))
                doc.Save(writer);
            return sb.ToString();
        }
        catch (XmlException)
        {
            return null;
        }
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.##} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.##} MB",
    };

    public static string FormatDuration(TimeSpan t) => t.TotalMilliseconds < 1000
        ? $"{t.TotalMilliseconds:0} ms"
        : $"{t.TotalSeconds:0.00} s";
}
