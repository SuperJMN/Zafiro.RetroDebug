using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RetroDebug;

internal sealed record Reply(JsonNode? Result, string? Error = null, int Code = 0)
{
    public static Reply Failure(Exception e) => new(null, e.Message, e is CheckFailed ? 2 : 1);
    public static Reply Parse(string? line) => line == null
        ? throw new IOException("Session process exited without replying.")
        : JsonSerializer.Deserialize<Reply>(line)!;
}

// The client holds the mutex through the response, including the first start.
// Requests never race a close or get replayed after an ambiguous disconnect.
internal static class Transport
{
    private static string PipeName(string session)
    {
        var scope = $"{Environment.UserName}\0{Environment.CurrentDirectory}\0{session}";
        return "retrodebug-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..32];
    }

    public static Reply Request(string session, string[] command)
    {
        var name = PipeName(session);
        using var gate = new Mutex(false, name + "-gate");
        try
        {
            if (!gate.WaitOne(TimeSpan.FromMinutes(2))) throw new TimeoutException("Session busy.");
        }
        catch (AbandonedMutexException) { }
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            try { pipe.Connect(120); }
            catch (TimeoutException)
            {
                if (command[0] != "open")
                    throw new InvalidOperationException($"Session '{session}' is not open in this directory. Run retrodebug open ROM.");
                return Start(name, command);
            }
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, leaveOpen: true);
            writer.WriteLine(JsonSerializer.Serialize(command));
            return Reply.Parse(reader.ReadLine());
        }
        finally { gate.ReleaseMutex(); }
    }

    private static Reply Start(string name, string[] command)
    {
        var exe = Environment.ProcessPath!;
        // Detach from the invoking terminal's process group on Linux.
        var detach = OperatingSystem.IsLinux() && File.Exists("/usr/bin/setsid");
        var start = new ProcessStartInfo(detach ? "/usr/bin/setsid" : exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (detach) start.ArgumentList.Add(exe);
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        start.ArgumentList.Add("__session");
        start.ArgumentList.Add(name);
        using var process = Process.Start(start)!;
        process.StandardInput.WriteLine(JsonSerializer.Serialize(command));
        process.StandardInput.Close();
        var line = process.StandardOutput.ReadLine();
        if (line == null) throw new IOException("Could not start debugger. " + process.StandardError.ReadToEnd());
        return Reply.Parse(line);
    }

    public static async Task Serve(string name, TextWriter output)
    {
        Console.SetError(TextWriter.Null);
        using var host = new Workspace();
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var opened = host.Run(JsonSerializer.Deserialize<string[]>(Console.ReadLine()!)!);
        output.WriteLine(JsonSerializer.Serialize(opened));
        output.Flush();
        while (host.Active)
        {
            using var idle = new CancellationTokenSource(TimeSpan.FromHours(1));
            try { await pipe.WaitForConnectionAsync(idle.Token); }
            catch (OperationCanceledException) { break; }
            try
            {
                using var reader = new StreamReader(pipe, leaveOpen: true);
                using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(idle.Token);
                if (line != null)
                {
                    var reply = host.Run(JsonSerializer.Deserialize<string[]>(line)!);
                    writer.WriteLine(JsonSerializer.Serialize(reply));
                    if (OperatingSystem.IsWindows()) pipe.WaitForPipeDrain();
                }
            }
            catch (Exception e) when (e is IOException or JsonException or OperationCanceledException) { }
            finally { if (pipe.IsConnected) pipe.Disconnect(); }
        }
    }
}
