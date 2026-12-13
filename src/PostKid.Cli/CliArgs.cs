namespace PostKid.Cli;

/// <summary>Minimal argument parser: positionals, flags, and options with values (repeatable, --name=value allowed).</summary>
internal sealed class CliArgs
{
    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal)
    {
        "--read-only", "--no-history", "--json", "-i", "--include", "-h", "--help", "--version", "-q", "--quiet",
    };

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["-w"] = "--workspace", ["-e"] = "--env", ["-H"] = "--header", ["-d"] = "--data", ["-X"] = "--method",
        ["-o"] = "--output", ["-n"] = "--limit", ["-i"] = "--include", ["-h"] = "--help", ["-q"] = "--quiet",
    };

    private readonly Dictionary<string, List<string>> _options = new(StringComparer.Ordinal);

    public List<string> Positionals { get; } = [];

    public static CliArgs Parse(IReadOnlyList<string> args)
    {
        var result = new CliArgs();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg == "--")
            {
                result.Positionals.AddRange(args.Skip(i + 1));
                break;
            }
            if (arg.Length < 2 || arg[0] != '-' || (arg.Length > 1 && char.IsDigit(arg[1])))
            {
                result.Positionals.Add(arg);
                continue;
            }

            string name = arg;
            string? value = null;
            var eq = arg.IndexOf('=');
            if (arg.StartsWith("--", StringComparison.Ordinal) && eq > 2)
            {
                name = arg[..eq];
                value = arg[(eq + 1)..];
            }
            var canonical = Aliases.GetValueOrDefault(name, name);

            if (Flags.Contains(name) || Flags.Contains(canonical))
            {
                result.Add(canonical, value ?? "true");
                continue;
            }
            if (value is null)
            {
                if (i + 1 >= args.Count)
                    throw new CliException($"Option {name} needs a value.");
                value = args[++i];
            }
            result.Add(canonical, value);
        }
        return result;
    }

    private void Add(string name, string value)
    {
        if (!_options.TryGetValue(name, out var list))
            _options[name] = list = [];
        list.Add(value);
    }

    public bool Has(string name) => _options.ContainsKey(name);

    public string? Get(string name) => _options.TryGetValue(name, out var list) ? list[^1] : null;

    public IReadOnlyList<string> GetAll(string name) => _options.TryGetValue(name, out var list) ? list : [];

    public int? GetInt(string name)
    {
        var v = Get(name);
        if (v is null)
            return null;
        return int.TryParse(v, out var n) ? n : throw new CliException($"{name} expects a number, got \"{v}\".");
    }

    /// <summary>Repeated "key=value" options as a dictionary (later values win).</summary>
    public Dictionary<string, string>? GetPairs(string name, char separator)
    {
        var all = GetAll(name);
        if (all.Count == 0)
            return null;
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in all)
        {
            var idx = item.IndexOf(separator);
            if (idx <= 0)
                throw new CliException($"{name} expects \"key{separator}value\", got \"{item}\".");
            dict[item[..idx].Trim()] = item[(idx + 1)..].TrimStart();
        }
        return dict;
    }

    /// <summary>Names of options that were given but are not in <paramref name="known"/>.</summary>
    public void EnsureOnly(params string[] known)
    {
        var unknown = _options.Keys.Where(k => !known.Contains(k) && k is not ("--workspace" or "--help" or "--json" or "--no-history" or "--quiet")).ToList();
        if (unknown.Count > 0)
            throw new CliException($"Unknown option{(unknown.Count > 1 ? "s" : "")}: {string.Join(", ", unknown)}. Run `postkid help`.");
    }
}
