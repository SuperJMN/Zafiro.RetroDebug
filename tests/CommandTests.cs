using System.Diagnostics;
using System.Text.Json.Nodes;

namespace RetroDebug.Tests;

public sealed class CommandTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("retrodebug-test-");

    public CommandTests()
    {
        // Tiny cartridges with a loop and no external assets.
        var gb = new byte[32768];
        gb[0x100] = 0x18; gb[0x101] = 0xfe; // JR -2
        File.WriteAllBytes(PathFor("demo.gb"), gb);
        var sms = new byte[65536];
        sms[0] = 0x18; sms[1] = 0xfe;
        File.WriteAllBytes(PathFor("demo.sms"), sms);
        File.WriteAllBytes(PathFor("demo.gg"), sms);
        var nes = new byte[16 + 16384 + 8192];
        "NES\x1a"u8.CopyTo(nes);
        nes[4] = nes[5] = 1;
        nes[16] = 0x4c; nes[18] = 0x80; // JMP $8000
        nes[16 + 16384 - 3] = 0x80;
        File.WriteAllBytes(PathFor("demo.nes"), nes);
        var md = new byte[16384];
        Convert.FromHexString("00FFFE0000000200").CopyTo(md, 0);
        "SEGA MEGA DRIVE "u8.CopyTo(md.AsSpan(0x100));
        // MOVE.B #42,$FF0000 / BRA.S to itself
        Convert.FromHexString("13FC002A00FF000060FE").CopyTo(md, 0x200);
        File.WriteAllBytes(PathFor("demo.gen"), md);
        File.WriteAllText(PathFor("demo.sym"), "0208 Main()\nFF0000 score\nFF0001 player health\n");
    }

    private string PathFor(string file) => Path.Combine(root.FullName, file);
    public void Dispose() => root.Delete(true);

    private sealed record Result(int Code, string Output, string Error)
    {
        public JsonNode[] Success()
        {
            Assert.True(Code == 0, Error);
            return Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!).ToArray();
        }
    }

    private Result Run(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root.FullName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { Path.Combine(AppContext.BaseDirectory, "retrodebug.dll"), "--json" }
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(30000), "Timed out waiting for the CLI.");
        return new(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private Result Script(string commands)
    {
        File.WriteAllText(PathFor("test.rdbg"), commands);
        return Run("script", "test.rdbg");
    }

    [Theory]
    [InlineData("gb", "gb", "0xC100")]
    [InlineData("nes", "nes", "0x0002")]
    [InlineData("sms", "sms", "0xC000")]
    [InlineData("gg", "gg", "0xC000")]
    [InlineData("gen", "md", "0xFF0100")]
    public void Each_machine_runs_and_returns_real_screen_bytes(string extension, string system, string address)
    {
        var result = Script($"""
            open demo.{extension}
            step 1
            hold right+a
            run 2
            release
            write {address} 34FF
            read {address} --length 2 --signed
            screenshot "a frame.png"
            close
            """).Success();

        Assert.Equal(system, result[0]["system"]!.ToString());
        Assert.Equal(-204, result[6]["value"]!.GetValue<int>());
        Assert.Equal("89504E470D0A1A0A", Convert.ToHexString(File.ReadAllBytes(PathFor("a frame.png"))[..8]));
    }

    [Fact]
    public void A_script_can_stop_by_function_name_and_restore_a_snapshot()
    {
        var results = Script("""
            open demo.gen --symbols demo.sym
            break 'Main()'
            continue
            assert score == 42
            save before.mdstate
            write score 00
            assert score == 0
            load before.mdstate
            read score
            """).Success();

        Assert.Equal("breakpoint", results[2]["reason"]!.ToString());
        Assert.Equal(42, results[8]["value"]!.GetValue<int>());
    }

    [Fact]
    public void A_failed_assertion_reports_the_line_and_never_executes_the_next_command()
    {
        var failure = Script("""
            # a comment
            open demo.gen --symbols demo.sym
            step
            assert score != 42
            screenshot unexpected.png
            """);

        Assert.Equal(2, failure.Code);
        Assert.Contains("Line 4", failure.Error);
        Assert.Contains("Actual 42", failure.Error);
        Assert.False(File.Exists(PathFor("unexpected.png")));
    }

    [Fact]
    public void Frame_checks_include_the_starting_value_and_stop_on_the_first_match()
    {
        var results = Script("""
            open demo.gen --symbols demo.sym
            write score 00
            until "score >= 0x2a" --max-frames 4
            watch score --frames 3 --changes-only
            screenshot --every 2 --frames 5 --out frames
            """).Success();

        Assert.Equal(1, results[2]["frame"]!.GetValue<int>());
        Assert.Single(results[3]["samples"]!.AsArray());
        Assert.Equal(2, Directory.GetFiles(PathFor("frames")).Length);
    }

    [Fact]
    public void A_limit_is_not_a_successful_match()
    {
        var failure = Script("open demo.gen\nuntil 0xFF0000 == 100 --max-frames 2");
        Assert.Equal(2, failure.Code);
        Assert.Contains("frame +2", JsonNode.Parse(failure.Error)!["error"]!.ToString());
    }

    [Fact]
    public void Named_sessions_keep_independent_state_across_processes()
    {
        Run("--session", "a", "open", "demo.gen", "--symbols", "demo.sym").Success();
        Run("--session", "b", "open", "demo.gen").Success();
        try
        {
            Run("--session", "a", "write", "player health", "3A").Success();
            Run("--session", "b", "write", "0xFF0001", "3B").Success();
            var a = Run("--session", "a", "read", "player health").Success();
            var b = Run("--session", "b", "read", "0xFF0001").Success();
            Assert.Equal(58, a.Single()["value"]!.GetValue<int>());
            Assert.Equal(59, b.Single()["value"]!.GetValue<int>());
        }
        finally
        {
            Run("--session", "a", "close").Success();
            Run("--session", "b", "close").Success();
        }
        Assert.Equal(1, Run("--session", "a", "state").Code);
    }

    [Fact]
    public void Raw_commands_accept_structured_parameters_and_publish_their_schema()
    {
        var help = Run("call", "run_input_timeline", "--help", "--system", "sms").Success().Single();
        Assert.True(help["sms"]!["parameters"]!["segments"]!["required"]!.GetValue<bool>());
        var results = Script("""
            open demo.sms
            call run_input_timeline --segments '[{"buttons":"right","frames":2}]'
            """).Success();
        Assert.Equal(2, results[1][0]!["framesExecuted"]!.GetValue<int>());
    }

    [Fact]
    public void Invalid_options_fail_before_running_a_command()
    {
        var failure = Script("open demo.gen\nscreenshot unexpected.png --wrong 42");
        Assert.Equal(1, failure.Code);
        Assert.Contains("--wrong", failure.Error);
        Assert.False(File.Exists(PathFor("unexpected.png")));
    }

    [Fact]
    public void The_last_writer_is_the_instruction_that_tripped_the_watchpoint()
    {
        var results = Script("""
            open demo.gen --symbols demo.sym
            watchpoint score
            continue
            last-writer score
            """).Success();
        Assert.Equal("watchpoint", results[2]["reason"]!.ToString());
        Assert.Equal(42, results[3]["value"]!.GetValue<int>());
        Assert.Equal(results[2]["access"]!["pc"]!.ToString(), results[3]["pc"]!.ToString());
    }

    [Fact]
    public void Game_gear_labels_with_spaces_are_searchable_and_usable_in_expressions()
    {
        File.WriteAllText(PathFor("camera.sym"), "C3A0 camera staged row.Tiles\n");
        var results = Script("""
            open demo.gg --symbols camera.sym
            find STAGED
            write 'camera staged row.Tiles' FF
            assert 'camera staged row.Tiles' == -1 --signed
            """).Success();
        Assert.Equal("camera staged row.Tiles", results[1]["matches"]![0]!.ToString());
        Assert.Equal(-1, results[3]["actual"]!.GetValue<int>());
    }

    [Fact]
    public void A_z80_label_selects_the_secondary_bus_for_reads_and_writes()
    {
        File.WriteAllText(PathFor("sound.sym"), "z80:0100 phase\n");
        var results = Script("""
            open demo.gen --symbols sound.sym
            write phase 7B
            read phase
            read 0x0100 --space z80
            """).Success();
        Assert.Equal(123, results[2]["value"]!.GetValue<int>());
        Assert.Equal(123, results[3]["value"]!.GetValue<int>());
    }
}
