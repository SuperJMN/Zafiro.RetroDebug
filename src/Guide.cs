namespace RetroDebug;

internal static class Guide
{
    public static readonly Dictionary<string, string> Aliases = new()
    {
        ["state"] = "get_state",
        ["step"] = "step_instruction",
        ["over"] = "step_over",
        ["out"] = "step_out",
        ["continue"] = "continue_until_break",
        ["condition"] = "run_until_condition",
        ["registers"] = "read_registers",
        ["breakpoints"] = "list_breakpoints",
        ["clear-break"] = "clear_breakpoint",
        ["watchpoints"] = "list_watchpoints",
        ["clear-watch"] = "clear_watchpoint",
        ["resolve"] = "resolve_symbol",
        ["load"] = "load_state",
        ["vdp"] = "read_vdp_state",
        ["ppu"] = "read_ppu_state",
        ["psg"] = "read_psg_state",
        ["ym2612"] = "read_fm_state",
        ["fm"] = "read_fm_state",
        ["z80"] = "read_z80_registers",
        ["palette"] = "dump_palette",
        ["tileset"] = "dump_tileset",
        ["tilemap"] = "dump_tilemap",
        ["oam"] = "dump_oam",
        ["region"] = "read_screen_region",
        ["observe"] = "observe_execution",
        ["timeline"] = "run_input_timeline",
        ["endpoint"] = "get_command_endpoint"
    };

    private static readonly Dictionary<string, string> Commands = new()
    {
        ["open"] = "ROM [--symbols FILE] [--system gb|nes|sms|gg|md] [--command-port 0] [loader options]",
        ["close"] = "  End this session and release its process",
        ["run"] = "[FRAMES]   Advance 1..600 frames",
        ["press"] = "right+a [--frames N] [--player N]   Hold, run and release",
        ["hold"] = "BUTTONS [--player N]   Keep buttons down between calls",
        ["release"] = "[--player N]",
        ["read"] = "NAME|ADDRESS ... [--length N] [--endian little|big] [--signed] [--space SPACE]",
        ["write"] = "NAME|ADDRESS HEXBYTES [--space SPACE]",
        ["symbols"] = "FILE   Load symbols from a .sym file",
        ["find"] = "[TEXT] [--limit N]   Search symbol names, ignoring case",
        ["break"] = "NAME|ADDRESS [--condition EXPR] [--bank N] [--cpu m68k|z80]",
        ["watchpoint"] = "NAME|ADDRESS [--access write|read] [--length N] [--space SPACE]",
        ["last-writer"] = "NAME|ADDRESS [--space SPACE]",
        ["disassemble"] = "[NAME|ADDRESS] [--count N] [--cpu m68k|z80]   Defaults to current PC",
        ["watch"] = "NAME|ADDRESS [--frames N] [--changes-only] [read options]   Sample from frame +0",
        ["until"] = "'NAME >= 5' [--max-frames N] [read options]   Check now and after each frame",
        ["assert"] = "'NAME == NUMBER' [read options]   Exit 2 if false",
        ["trace"] = "writes|video|psg|fm|until-write [options]   See the corresponding trace_* operation",
        ["sprites"] = "  Inspect sprite attributes or OAM",
        ["screenshot"] = "[FILE.png] or --every N --frames N --out DIR",
        ["audio"] = "FILE.wav [--frames N]   Capture Sega audio",
        ["save"] = "FILE   Save emulator state",
        ["script"] = "FILE.rdbg|-   Run in an isolated process, stopping at the first error",
        ["call"] = "OPERATION [arguments] [--option VALUE]   Arrays and objects use JSON",
        ["capabilities"] = "[--system ID] [--json]   List operations, their descriptions and parameter schemas",
        ["mcp"] = "--system ID [--command-port 0]   Serve that console's native tools over stdio"
    };

    public static object Describe(string? topic, string? system, bool json)
    {
        if (topic == null && !json) return """
            retrodebug [--session NAME] [--json] COMMAND [OPTIONS]
            Open a ROM in this directory, then issue commands against the paused session.

            open ROM [--symbols FILE] [--system gb|nes|sms|gg|md]    state   reset   close
            run [FRAMES]    step [N]    over    out    continue    break NAME    breakpoints
            registers    disassemble    read NAME ...    write NAME HEX    symbols FILE    find TEXT
            watch NAME    watchpoint NAME    last-writer NAME    trace writes    condition EXPR
            hold BUTTONS    press right+a --frames 60    release    timeline    observe
            screenshot FILE    sprites    tilemap    tileset    region    audio FILE    save FILE    load FILE
            until 'x >= 100' --max-frames 120    assert 'lives == 3'    script FILE.rdbg    script -
            md vdp    md ym2612    md z80    nes mapper    gb oam    sms vdp    gg psg

            COMMAND --help    capabilities [--system ID] [--json]    call OPERATION --help
            mcp --system ID     Native stdio mode, independent of CLI sessions
            """;

        var targets = system == null ? Target.All : [Target.Find(system)];
        if (topic == null || topic == "capabilities")
        {
            if (json) return new
            {
                commands = Commands,
                aliases = Aliases,
                systems = targets.ToDictionary(
                t => t.Id, t => new { extensions = t.Extensions, operations = t.Operations.ToDictionary(p => p.Key, p => p.Value.Schema()) })
            };
            return string.Join("\n", Commands.Select(kv => $"{kv.Key} {kv.Value}")) +
                "\n" + string.Join("  ", Aliases.Select(a => $"{a.Key}={a.Value}")) +
                "\n" + string.Join("\n", targets.Select(t => $"{t.Id} ({t.Operations.Count})  {string.Join(" ", t.Operations.Keys.Order())}"));
        }
        if (Commands.TryGetValue(topic, out var help)) return $"retrodebug {topic} {help}";
        if (topic == "mapper") return "retrodebug nes mapper   Show the active cartridge mapper";
        var key = Aliases.GetValueOrDefault(topic, topic.Replace('-', '_'));
        var matches = targets.Where(t => t.Operations.ContainsKey(key)).ToArray();
        if (matches.Length == 0) throw new ArgumentException($"Unknown operation '{topic}'. Try capabilities.");
        if (json) return matches.ToDictionary(t => t.Id, t => t.Operations[key].Schema());
        return string.Join("\n", matches.GroupBy(t => t.Tools).Select(g =>
        {
            var op = g.First().Operations[key];
            return $"[{string.Join("/", g.Select(t => t.Id))}] {topic} {op.Usage}\n{op.Description}";
        }));
    }
}
