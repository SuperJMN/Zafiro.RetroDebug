using System.Text.Json;
using System.Text.Json.Nodes;
using RetroDebug;

var output = Console.Out;
Console.SetOut(TextWriter.Null); // Keep emulator diagnostics out of structured output.
if (args is ["__session", var pipe])
{
    await Transport.Serve(pipe, output);
    return 0;
}

var tokens = args.ToList();
bool json = tokens.Remove("--json");

string? Option(string key)
{
    var i = tokens.IndexOf(key);
    if (i < 0) return null;
    if (i + 1 == tokens.Count || tokens[i + 1].StartsWith("--")) throw new ArgumentException($"Missing {key} value.");
    var value = tokens[i + 1];
    tokens.RemoveRange(i, 2);
    return value;
}

void Print(JsonNode? data)
{
    if (json) { output.WriteLine(data?.ToJsonString() ?? "null"); return; }
    if (data is JsonObject obj)
    {
        if (obj["instructions"] is JsonArray instructions && obj["address"] != null)
        {
            Print(instructions);
            return;
        }
        if (obj["address"] is { } address && obj["bytes"] is { } bytes && (obj["mnemonic"] ?? obj["text"]) is { } mnemonic)
        {
            var code = obj["mnemonic"] != null ? Convert.ToHexString(Convert.FromBase64String(bytes.ToString())) : bytes.ToString();
            var label = uint.TryParse(address.ToString(), out var number) ? $"0x{number:X4}" : address.ToString();
            output.WriteLine($"{label,-10} {code,-20} {mnemonic} {obj["symbol"]}".TrimEnd());
            return;
        }
        if (obj.ContainsKey("hex") && obj["symbol"] != null)
        {
            output.WriteLine($"{obj["symbol"]} = {obj["value"] ?? obj["hex"]}  ({obj["address"]})");
            return;
        }
        if (obj["state"] is JsonObject state && obj["reason"] != null)
        {
            obj["pc"] = state["cpu"]?["pc"]?.DeepClone();
            obj.Remove("state");
        }
        if (obj["path"] != null && obj.Count == 2) { output.WriteLine(obj["path"]); return; }
    }
    if (data is JsonArray array) { foreach (var item in array) Print(item); return; }
    output.WriteLine(data?.ToJsonString() ?? "null");
}

int Finish(Reply reply, bool print = true)
{
    if (reply.Error != null)
        Console.Error.WriteLine(json ? JsonSerializer.Serialize(new { error = reply.Error, code = reply.Code }) : reply.Error);
    else if (print) Print(reply.Result);
    return reply.Code;
}

try
{
    var session = Option("--session") ?? "default";
    if (tokens is ["--version"]) { output.WriteLine(typeof(Workspace).Assembly.GetName().Version?.ToString(3)); return 0; }
    if (tokens.Remove("--help") || tokens.Remove("-h") || tokens.Count == 0 || tokens[0] is "help" or "capabilities")
    {
        var system = Option("--system");
        if (tokens.FirstOrDefault() == "help") tokens.RemoveAt(0);
        if (Target.All.Any(t => t.Id == tokens.FirstOrDefault())) { system = tokens[0]; tokens.RemoveAt(0); }
        if (tokens.Count > 1 && tokens[0] == "call") tokens.RemoveAt(0);
        var help = Guide.Describe(tokens.FirstOrDefault(), system, json);
        output.WriteLine(json ? JsonSerializer.Serialize(help) : help);
        return 0;
    }
    if (tokens[0] == "script")
    {
        if (tokens.Count != 2) throw new ArgumentException("Usage: retrodebug script FILE|-");
        using var workspace = new Workspace();
        using var input = tokens[1] == "-" ? Console.In : File.OpenText(tokens[1]);
        return Finish(workspace.Script(input, Print), false);
    }
    if (tokens[0] == "mcp")
    {
        var options = new Args(tokens.Skip(1).ToArray());
        var target = Target.Find(options.Take("system") ?? options.Need("system"));
        var port = options.Number("command-port", -1, 0, 65535);
        options.End();
        await target.ServeMcp(port < 0 ? null : port);
        return 0;
    }
    return Finish(Transport.Request(session, tokens.ToArray()));
}
catch (Exception e) { return Finish(Reply.Failure(e)); }
