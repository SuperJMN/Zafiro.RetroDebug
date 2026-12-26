using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Zafiro.GameBoy.Debug.Core;
using Zafiro.GameBoy.Debug.Emulator;
using Zafiro.GameBoy.Debug.Mcp;
using Zafiro.MasterSystem.Debug.Emulator;
using Zafiro.MasterSystem.Debug.Mcp;
using Zafiro.MegaDrive.Debug.Emulator;
using Zafiro.MegaDrive.Debug.Mcp;
using Zafiro.Nes.Debug.Mcp;

namespace RetroDebug;

internal sealed record Target(string Id, Type Tools, params string[] Extensions)
{
    internal static readonly Target[] All =
    [
        new("gb", typeof(GameBoyDebugTools), ".gb", ".gbc"),
        new("nes", typeof(NesDebugTools), ".nes"),
        new("sms", typeof(SmsDebugTools), ".sms"),
        new("gg", typeof(SmsDebugTools), ".gg"),
        new("md", typeof(MegaDriveDebugTools), ".gen", ".md", ".bin", ".smd")
    ];

    public static Target Find(string id) => All.FirstOrDefault(t => t.Id == id)
        ?? throw new ArgumentException($"Unknown system '{id}'. Choose gb, nes, sms, gg or md.");

    public static Target Detect(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".zip")
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(path);
            var formats = zip.Entries.Select(e => Path.GetExtension(e.Name).ToLowerInvariant())
                .Where(e => All.Any(t => t.Extensions.Contains(e))).Distinct().ToArray();
            if (formats.Length == 1) ext = formats[0];
        }
        return All.FirstOrDefault(t => t.Extensions.Contains(ext))
            ?? throw new ArgumentException("Cannot detect the system. Use open ROM --system gb|nes|sms|gg|md.");
    }

    public Dictionary<string, Operation> Operations { get; } = Tools.GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Where(m => m.IsDefined(typeof(McpServerToolAttribute)))
        .ToDictionary(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name!, m => new Operation(m));

    public void Register(IServiceCollection services, int? port)
    {
        if (port != null && Id != "gb") throw new ArgumentException("--command-port requires Game Boy.");
        switch (Id)
        {
            case "gb":
                services.AddLogging();
                services.AddSingleton<ManagedGameBoyDebugSession>();
                services.AddSingleton(sp => new SynchronizedGameBoyDebugSession(sp.GetRequiredService<ManagedGameBoyDebugSession>()));
                services.AddSingleton<IGameBoyDebugSession>(sp => sp.GetRequiredService<SynchronizedGameBoyDebugSession>());
                services.AddSingleton(sp => new RealtimeRunner(sp.GetRequiredService<SynchronizedGameBoyDebugSession>()));
                services.AddSingleton(sp => new CommandEndpointService(port,
                    sp.GetRequiredService<ManagedGameBoyDebugSession>(), sp.GetRequiredService<SynchronizedGameBoyDebugSession>(),
                    sp.GetRequiredService<ILogger<CommandEndpointService>>()));
                services.AddHostedService(sp => sp.GetRequiredService<CommandEndpointService>());
                break;
            case "nes": services.AddNesDebugSession(); break;
            case "md": services.AddSingleton<MegaDriveDebugSession>(); break;
            default: services.AddSingleton<SmsDebugSession>(); break;
        }
    }

    public async Task ServeMcp(int? port)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = AppContext.BaseDirectory,
            DisableDefaults = true
        });
        builder.Logging.AddConsole(c => c.LogToStandardErrorThreshold = LogLevel.Trace);
        Register(builder.Services, port);
        builder.Services.AddMcpServer().WithStdioServerTransport().WithToolsFromAssembly(Tools.Assembly);
        await builder.Build().RunAsync();
    }
}

// Use the same public methods and parameter metadata as the console adapters.
// CLI requests are ordinary calls in the session process, without a protocol round trip.
internal sealed class Operation(MethodInfo method)
{
    private readonly ParameterInfo[] inputs = method.GetParameters().Skip(1)
        .Where(p => p.ParameterType != typeof(CancellationToken)).ToArray();
    public string Description => method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "";
    public string Usage => string.Join(" ", inputs.Select(p => p.HasDefaultValue
        ? $"[--{Args.Kebab(p.Name!)} {p.DefaultValue ?? "VALUE"}]" : $"<{p.Name}>"));

    public object Schema() => new
    {
        description = Description,
        parameters = inputs.ToDictionary(p => p.Name!, p => new
        {
            required = !p.HasDefaultValue,
            defaultValue = p.HasDefaultValue ? p.DefaultValue : null,
            schema = JsonSerializerOptions.Web.GetJsonSchemaAsNode(p.ParameterType)
        })
    };

    public JsonNode? Call(IServiceProvider services, Args args)
    {
        var parameters = method.GetParameters();
        var values = new object?[parameters.Length];
        values[0] = services.GetRequiredService(parameters[0].ParameterType);
        foreach (var p in inputs)
        {
            var raw = args.Take(Args.Kebab(p.Name!)) ?? args.Next();
            values[p.Position] = raw != null ? Parse(raw, p.ParameterType) : p.HasDefaultValue ? p.DefaultValue
                : throw new ArgumentException($"Missing {p.Name}. Usage: {Usage}");
        }
        args.End();
        if (parameters[^1].ParameterType == typeof(CancellationToken)) values[^1] = CancellationToken.None;
        var result = method.Invoke(null, BindingFlags.DoNotWrapExceptions, null, values, null);
        if (result is CallToolResult envelope) result = envelope.Content.Single();
        if (result is ImageContentBlock image) return Json.Node(new { image.MimeType, data = image.DecodedData });
        var data = result is TextContentBlock text ? JsonNode.Parse(text.Text!) : Json.Node(result);
        if (data is JsonObject obj && obj["error"] is JsonObject error)
            throw new InvalidOperationException(error["message"]?.ToString() ?? error.ToJsonString());
        return data;
    }

    private static object? Parse(string raw, Type type)
    {
        if (type == typeof(string)) return raw;
        if (type == typeof(string[]) && !raw.StartsWith('['))
            return raw.Split([' ', ',', '+'], StringSplitOptions.RemoveEmptyEntries);
        if (type == typeof(bool)) return bool.Parse(raw);
        return JsonSerializer.Deserialize(raw, type, JsonSerializerOptions.Web);
    }
}

internal static class Json
{
    public static JsonNode? Node(object? value) => JsonSerializer.SerializeToNode(value, JsonSerializerOptions.Web);
}
