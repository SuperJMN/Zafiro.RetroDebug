using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RetroDebug;

internal sealed partial class Session
{
    // Do not sample or assert past a stop in the middle of a frame.
    private void Advance(int frames)
    {
        var run = Call("run_frame", frames.ToString())!;
        if (run["hitBreakpoint"]?.GetValue<bool>() == true ||
            (run["framesExecuted"] ?? run["framesRun"])?.ToString() != frames.ToString() ||
            run["reason"]?.ToString() is not (null or "frame_complete" or "frames_completed"))
            throw new InvalidOperationException($"Execution interrupted ({run["reason"] ?? "breakpoint"}). Inspect state before continuing.");
    }

    private JsonNode? Watch(Args args)
    {
        var name = args.Need("address or symbol");
        var format = Format.Parse(args, 4);
        var frames = args.Number("frames", 60, 1, 36000);
        var changes = args.Take("changes-only") != null;
        args.End();
        var samples = new List<object>();
        long? previous = null;
        for (var i = 0; i <= frames; i++)
        {
            if (i > 0) Advance(1);
            var value = Sample(name, format).Value;
            if (!changes || value != previous) samples.Add(new { frame = i, value });
            previous = value;
        }
        return Json.Node(new { symbol = name, frames, samples });
    }

    private JsonNode? Check(string command, Args args)
    {
        var format = Format.Parse(args, 4);
        var limit = command == "until" ? args.Number("max-frames", 120, 0, 36000) : 0;
        var expression = string.Join(' ', args.Rest());
        args.End();
        var match = Regex.Match(expression, @"^(.+?)\s*(==|!=|>=|<=|>|<)\s*(-?[0-9]+|0[xX][a-fA-F0-9]+|\$[a-fA-F0-9]+)$");
        if (!match.Success) throw new ArgumentException("Expected SYMBOL or ADDRESS compared with a number, e.g. 'lives >= 3'.");
        var name = match.Groups[1].Value;
        var text = match.Groups[3].Value;
        var expected = text.StartsWith('$') ? Convert.ToInt64(text[1..], 16)
            : text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt64(text, 16) : long.Parse(text);
        for (var frame = 0; ; frame++)
        {
            var reading = Sample(name, format);
            var actual = reading.Value;
            bool met = match.Groups[2].Value switch
            {
                "==" => actual == expected,
                "!=" => actual != expected,
                ">" => actual > expected,
                ">=" => actual >= expected,
                "<" => actual < expected,
                _ => actual <= expected
            };
            if (met) return Json.Node(new { expression, frame, actual, met });
            if (frame == limit) throw new CheckFailed($"{expression} failed at frame +{frame}. Actual {actual}.");
            Advance(1);
        }
    }

    private static string NewFile(string path)
    {
        var full = Path.GetFullPath(path);
        if (File.Exists(full) || Directory.Exists(full)) throw new IOException($"Already exists: {full}");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        return full;
    }

    private static object Store(string path, JsonNode? content)
    {
        var bytes = Convert.FromBase64String(content?.ToString() ?? throw new InvalidOperationException("No artifact returned."));
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        file.Write(bytes);
        return new { path, bytes = bytes.Length };
    }

    private JsonNode? Artifact(string command, Args args)
    {
        var path = NewFile(args.Need("output path"));
        if (command == "audio")
        {
            var frames = args.Number("frames", 60, 1, 600);
            args.End();
            var audio = Call("capture_audio", frames.ToString())!;
            audio["artifact"] = Json.Node(Store(path, audio["wavBase64"]));
            audio.AsObject().Remove("wavBase64");
            return audio;
        }
        args.End();
        if (Sega) return Json.Node(Store(path, Call("save_state")!["stateBase64"]));
        return Call("save_state", path);
    }

    private JsonNode? Screenshot(Args args)
    {
        var output = args.Take("out") ?? args.Next() ?? (args.Has("every") ? "frames" : "screen.png");
        if (!args.Has("every"))
        {
            args.End();
            return Json.Node(Store(NewFile(output), Call("capture_screen")!["data"]));
        }
        var every = args.Number("every", 1, 1, 600);
        var frames = args.Number("frames", every, 1, 36000);
        args.End();
        if (frames < every) throw new ArgumentException("--frames must be at least --every.");
        var files = new List<object>();
        for (int i = every; i <= frames; i += every)
        {
            var path = NewFile(Path.Combine(output, $"frame-{i:D6}.png"));
            Advance(every);
            files.Add(Store(path, Call("capture_screen")!["data"]));
        }
        if (frames % every != 0) Advance(frames % every);
        return Json.Node(new { frames, files });
    }
}

internal sealed class CheckFailed(string message) : Exception(message);
