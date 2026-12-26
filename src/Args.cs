using System.Text.RegularExpressions;

namespace RetroDebug;

internal sealed class Args
{
    private readonly Queue<string> words = new();
    private readonly Dictionary<string, string> options = new();

    public Args(params string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) { words.Enqueue(args[i]); continue; }
            var key = Kebab(args[i][2..]);
            var value = key is "changes-only" or "signed" ? "true"
                : i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i]
                : throw new ArgumentException($"Missing value for --{key}.");
            Set(key, value);
        }
    }

    public static string Kebab(string name) => Regex.Replace(name, "[A-Z]", "-$0").ToLowerInvariant();
    public string[] Rest() { var result = words.ToArray(); words.Clear(); return result; }
    public string? Get(string key) => options.GetValueOrDefault(key);
    public bool Has(string key) => options.ContainsKey(key);
    public string? Next() => words.TryDequeue(out var value) ? value : null;
    public string Need(string name) => Next() ?? throw new ArgumentException($"Missing {name}.");
    public string? Take(string key) => options.Remove(key, out var value) ? value : null;
    public void Set(string key, string value)
    {
        if (!options.TryAdd(key, value)) throw new ArgumentException($"Duplicate --{key}.");
    }

    public void Rename(string key, string replacement)
    {
        if (Take(key) is { } value) Set(replacement, value);
    }

    public int Number(string key, int fallback, int min, int max)
    {
        var text = Take(key);
        if (text == null) return fallback;
        return int.TryParse(text, out var n) && n >= min && n <= max ? n
            : throw new ArgumentException($"--{key} must be {min}..{max}.");
    }

    public void End()
    {
        if (words.Count != 0) throw new ArgumentException($"Unexpected argument '{words.Peek()}'.");
        if (options.Count != 0) throw new ArgumentException($"Unexpected option --{options.Keys.First()}.");
    }
}
