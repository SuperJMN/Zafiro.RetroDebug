using Microsoft.Extensions.DependencyInjection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zafiro.GameBoy.Debug.Mcp;

namespace RetroDebug;

internal sealed partial class Session : IDisposable
{
    private readonly ServiceProvider services;
    public Target Target { get; }
    private bool Sega => Target.Id is "sms" or "gg" or "md";
    private bool Sms => Target.Id is "sms" or "gg";

    public Session(Target target, int? port)
    {
        Target = target;
        var collection = new ServiceCollection();
        target.Register(collection, port);
        services = collection.BuildServiceProvider();
    }

    public void Dispose() => services.Dispose();

    public static (Session, JsonNode?) Open(Args args)
    {
        var path = Path.GetFullPath(args.Need("ROM"));
        if (!File.Exists(path)) throw new FileNotFoundException($"ROM not found: {path}");
        var target = args.Take("system") is { } id ? Target.Find(id) : Target.Detect(path);
        var symbols = args.Take("symbols");
        var port = args.Number("command-port", -1, 0, 65535);
        var session = new Session(target, port < 0 ? null : port);
        try
        {
            args.Set("path", path);
            if (session.Sms) args.Set("system", target.Id);
            var rom = session.Invoke("load_rom", args);
            var count = symbols == null ? 0 : session.Symbols(new Args(symbols));
            CommandEndpointState? endpoint = null;
            if (port >= 0)
            {
                var service = session.services.GetRequiredService<CommandEndpointService>();
                service.StartAsync(default).GetAwaiter().GetResult();
                endpoint = service.State;
            }
            return (session, Json.Node(new { system = target.Id, path, title = rom?["title"], symbols = count, endpoint }));
        }
        catch { session.Dispose(); throw; }
    }

    private int Symbols(Args args)
    {
        var data = Invoke("load_symbols", args);
        return data is JsonArray list ? list.Count : data!["symbolCount"]!.GetValue<int>();
    }

    private JsonNode? Invoke(string name, Args args)
    {
        if (!Target.Operations.TryGetValue(name, out var operation))
            throw new ArgumentException($"Unknown {Target.Id} operation '{name}'. See retrodebug capabilities --system {Target.Id}.");
        if (name == "load_symbols") return LoadSymbols(args);
        if (Sega && name is "read_symbol" or "resolve_symbol")
        {
            var original = args.Take("name") ?? args.Need("symbol");
            args.Set("name", Token(original));
            var result = operation.Call(services, args);
            if (name == "resolve_symbol") result!["name"] = original;
            return result;
        }
        return operation.Call(services, args);
    }

    private JsonNode? Call(string name, params string[] args) => Invoke(name, new Args(args));

    public JsonNode? Execute(string command, Args args)
    {
        if (Target.All.Any(t => t.Id == command))
        {
            if (command != Target.Id) throw new ArgumentException($"This session is {Target.Id}, not {command}.");
            command = args.Need("operation");
        }
        switch (command)
        {
            case "call": return Invoke(args.Need("operation").Replace('-', '_'), args);
            case "find": return Find(args);
            case "symbols": return Json.Node(new { symbols = Symbols(args) });
            case "read": return Read(args);
            case "write": return Write(args);
            case "watch": return Watch(args);
            case "until": case "assert": return Check(command, args);
            case "screenshot": return Screenshot(args);
            case "save": case "audio": return Artifact(command, args);
            case "observe":
                if (!Sega) args.Rename("frames", "frame-count");
                return Invoke("observe_execution", args);
            case "run":
                if (!Sega) args.Rename("frames", "count");
                return Invoke("run_frame", args);
            case "press":
            case "hold":
            case "release":
                var buttons = command == "release" ? "" : args.Need("buttons");
                args.Set("buttons", buttons);
                if (!Sega) args.Rename("frames", "frame-count");
                return Invoke(command == "press" ? "press_buttons" : "set_joypad", args);
            case "break":
            case "watchpoint":
            case "last-writer":
                var location = args.Need("address or symbol");
                args.Set("address", Address(location, args, command == "break" ? "cpu" : "space", command == "break"));
                if (!Sega) args.Rename("access", "mode");
                return Invoke(command switch
                {
                    "break" => "set_breakpoint",
                    "last-writer" => "find_last_writer",
                    _ => !Sega && args.Has("length") ? "set_watchpoint_range" : "set_watchpoint"
                }, args);
            case "disassemble":
                var cpu = args.Get("cpu");
                var start = args.Next();
                var pc = start == null ? Call(cpu == "z80" ? "read_z80_registers" : "read_registers")!["pc"]!.ToString()
                    : Address(start, args, "cpu");
                args.Set("address", pc);
                if (!Sega) args.Rename("count", "instruction-count");
                return Invoke("disassemble", args);
            case "trace":
                var kind = args.Need("trace type");
                if (!Sega && kind == "video")
                {
                    args.Rename("frames", "frame-count");
                    args.Rename("max-entries", "max-events");
                }
                return Invoke(kind switch
                {
                    "video" when Target.Id == "nes" => "trace_ppu_register_writes",
                    "video" or "fm" or "psg" => $"trace_{kind}_writes",
                    "writes" => "trace_writes",
                    "until-write" => "trace_until_write",
                    _ => throw new ArgumentException("Expected writes, video, fm, psg or until-write.")
                }, args);
            case "sprites": return Invoke(Sega ? "dump_sprites" : "dump_oam", args);
            case "mapper" when Target.Id == "nes":
                args.End();
                return Json.Node(new { mapper = Call("get_state")!["mapper"] });
            default: return Invoke(Guide.Aliases.GetValueOrDefault(command, command.Replace('-', '_')), args);
        }
    }

    private static bool IsAddress(string value) =>
        Regex.IsMatch(value, @"^(?:0[xX][0-9a-fA-F]+|\$[0-9a-fA-F]+|[0-9]+)$");

    private static string Literal(string value) =>
        uint.TryParse(value, out var number) ? $"0x{number:X}" : value;

    private string Address(string name, Args args, string selector, bool breakpoint = false)
    {
        if (IsAddress(name)) return Literal(name);
        var symbol = Call("resolve_symbol", name)!;
        if (breakpoint && Sms && symbol["bank"] is { } bank && !args.Has("bank"))
            args.Set("bank", bank.ToString());
        if (Target.Id == "md" && symbol["cpu"]?.ToString() == "z80" && !args.Has(selector))
            args.Set(selector, "z80");
        return symbol["address"]!.ToString();
    }

    private JsonNode? Write(Args args)
    {
        var address = Address(args.Need("address or symbol"), args, "space");
        var bytes = Convert.FromHexString(args.Need("hex bytes").Replace(" ", ""));
        args.Set("address", address);
        if (Sega) args.Set("hex", Convert.ToHexString(bytes));
        else args.Set("bytes", "[" + string.Join(",", bytes) + "]");
        return Invoke("write_memory", args);
    }

    private sealed record Reading(string Symbol, string Address, string Hex, long? Value);

    private sealed record Format(int Length, string? Space, bool Big, bool Signed)
    {
        public static Format Parse(Args args, int max = 4096)
        {
            var length = args.Number("length", 1, 1, max);
            var endian = args.Take("endian") ?? "little";
            if (endian is not ("little" or "big")) throw new ArgumentException("Expected --endian little|big.");
            return new(length, args.Take("space"), endian == "big", args.Take("signed") != null);
        }
    }

    private Reading Sample(string name, Format format)
    {
        var direct = IsAddress(name);
        var args = new Args(direct ? Literal(name) : name, format.Length.ToString());
        if (format.Space != null)
        {
            if (!direct) throw new ArgumentException("--space requires an address.");
            args.Set("space", format.Space);
        }
        var result = Invoke(direct ? "read_memory" : "read_symbol", args)!;
        var data = Convert.FromBase64String(result["bytes"]!.ToString());
        long? value = null;
        if (data.Length is >= 1 and <= 4)
        {
            long n = 0;
            foreach (var b in format.Big ? data : data.Reverse()) n = n * 256 + b;
            long range = 1L << (8 * data.Length);
            value = format.Signed && n >= range / 2 ? n - range : n;
        }
        var address = result["address"]!.ToString();
        if (Sega) address = "0x" + uint.Parse(address).ToString(Target.Id == "md" ? "X6" : "X4");
        return new(name, address, Convert.ToHexString(data), value);
    }

    private JsonNode? Read(Args args)
    {
        var format = Format.Parse(args, Sega ? 65536 : 4096);
        var names = args.Rest();
        args.End();
        if (names.Length == 0) throw new ArgumentException("Expected one or more symbols or addresses.");
        var values = names.Select(n => Sample(n, format)).ToArray();
        return values.Length == 1 ? Json.Node(values[0]) : Json.Node(values);
    }
}
