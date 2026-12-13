using System.Globalization;
using System.Text.RegularExpressions;
using PostKid.Core.Models;

namespace PostKid.Core.Http;

/// <summary>
/// Replaces <c>{{name}}</c> placeholders. Scopes are searched in the order given
/// (PostKid uses: environment, then collection, then globals). Built-in dynamic
/// variables start with <c>$</c>: $guid, $timestamp, $isoTimestamp, $randomInt.
/// Unknown placeholders are left untouched so the user can see what is missing.
/// </summary>
public sealed partial class VariableResolver
{
    private const int MaxDepth = 8;
    private readonly List<Dictionary<string, string>> _scopes = [];

    public static VariableResolver Empty { get; } = new();

    public VariableResolver(params IEnumerable<KeyValueEntry>?[] scopesInPriorityOrder)
    {
        foreach (var scope in scopesInPriorityOrder)
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            if (scope is not null)
            {
                foreach (var entry in scope)
                {
                    if (entry.Enabled && !string.IsNullOrWhiteSpace(entry.Key))
                        dict.TryAdd(entry.Key.Trim(), entry.Value);
                }
            }
            _scopes.Add(dict);
        }
    }

    [GeneratedRegex(@"\{\{\s*([^{}]+?)\s*\}\}")]
    private static partial Regex Placeholder();

    public bool TryGet(string name, out string value)
    {
        foreach (var scope in _scopes)
        {
            if (scope.TryGetValue(name, out value!))
                return true;
        }

        var dynamicValue = Dynamic(name);
        value = dynamicValue ?? "";
        return dynamicValue is not null;
    }

    public string Resolve(string? input)
    {
        if (string.IsNullOrEmpty(input) || !input.Contains("{{", StringComparison.Ordinal))
            return input ?? "";

        var current = input;
        for (var depth = 0; depth < MaxDepth; depth++)
        {
            var replaced = Placeholder().Replace(current, m =>
                TryGet(m.Groups[1].Value, out var v) ? v : m.Value);
            if (replaced == current)
                break;
            current = replaced;
        }
        return current;
    }

    /// <summary>Names referenced by <paramref name="input"/> that no scope defines.</summary>
    public IReadOnlyList<string> FindUnresolved(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return [];
        return Placeholder().Matches(Resolve(input))
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static string? Dynamic(string name) => name switch
    {
        "$guid" or "$randomUUID" => Guid.NewGuid().ToString(),
        "$timestamp" => DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
        "$isoTimestamp" => DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
        "$randomInt" => Random.Shared.Next(0, 1001).ToString(CultureInfo.InvariantCulture),
        _ => null,
    };
}
