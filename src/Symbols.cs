using System.Text;
using System.Text.Json.Nodes;

namespace RetroDebug;

internal sealed partial class Session
{
    // RetroSharp labels can contain whitespace. Both Sega readers take only
    // a single token after the address. Encode names reversibly at that boundary.
    private static string Token(string name) =>
        name.Any(char.IsWhiteSpace) || name.StartsWith('%') ? "%" + Convert.ToHexString(Encoding.UTF8.GetBytes(name)) : name;

    private readonly HashSet<string> symbolNames = new(StringComparer.Ordinal);

    private JsonNode? Find(Args args)
    {
        var pattern = args.Next() ?? "";
        var limit = args.Number("limit", 20, 1, 1000);
        args.End();
        var matches = symbolNames.Where(n => n.Contains(pattern, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).ToArray();
        return Json.Node(new { total = matches.Length, matches = matches.Take(limit) });
    }

    private JsonNode? LoadSymbols(Args args)
    {
        var path = args.Take("path") ?? args.Need("symbol file");
        args.End();
        if (new FileInfo(path).Length > 4_194_304) throw new ArgumentException("Symbol file exceeds 4 MiB.");
        var lines = new List<string>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in File.ReadLines(path))
        {
            var text = raw.Split(';', '#')[0].Trim();
            if (text.Length == 0) continue;
            var pair = text.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (pair.Length != 2)
            {
                if (!Sega) continue;
                throw new ArgumentException($"Invalid symbol line: {text}");
            }
            if (!Sega)
            {
                names.TryAdd(pair[1], pair[1]);
                continue;
            }
            var token = Token(pair[1]);
            names.TryAdd(token, pair[1]);
            lines.Add($"{pair[0]} {token}");
        }

        if (!Sega)
        {
            var loaded = Target.Operations["load_symbols"].Call(services, new Args(path));
            symbolNames.UnionWith(names.Keys);
            return loaded;
        }

        var temp = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(temp, lines);
            var symbols = Target.Operations["load_symbols"].Call(services, new Args(temp))!.AsArray();
            foreach (var symbol in symbols)
                symbol!["name"] = names[symbol["name"]!.ToString()];
            symbolNames.Clear();
            symbolNames.UnionWith(symbols.Select(s => s!["name"]!.ToString()));
            return symbols;
        }
        finally { File.Delete(temp); }
    }
}
