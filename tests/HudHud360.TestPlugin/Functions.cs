using System.Diagnostics;
using System.Text.Json.Nodes;
using HudHud360.PluginSdk;

namespace HudHud360.TestPlugin;

// Test-only plugin functions used to verify isolation (timeouts, crashes, environment, output limits).
public sealed class Vat : IPluginFunction
{
    public string Name => "vat";
    public string? Description => "Adds VAT: amount * (1 + rate/100)";
    public JsonNode? Invoke(JsonObject args, CancellationToken ct)
    {
        var amount = args["amount"]?.GetValue<decimal>() ?? throw new PluginFunctionException("amount مطلوب");
        var rate = args["rate"]?.GetValue<decimal>() ?? 15m;
        return JsonValue.Create(Math.Round(amount * (1 + rate / 100m), 2));
    }
}

public sealed class Whoami : IPluginFunction
{
    public string Name => "whoami";
    public JsonNode? Invoke(JsonObject args, CancellationToken ct) => new JsonObject
    {
        ["pid"] = Environment.ProcessId,
        ["cwd"] = Environment.CurrentDirectory,
        ["secret"] = Environment.GetEnvironmentVariable("HUDHUD_TEST_SECRET"),
        ["envCount"] = Environment.GetEnvironmentVariables().Count
    };
}

public sealed class Hang : IPluginFunction
{
    public string Name => "hang";
    public JsonNode? Invoke(JsonObject args, CancellationToken ct) { var sw = Stopwatch.StartNew(); while (sw.Elapsed < TimeSpan.FromMinutes(5)) { } return null; }
}

public sealed class Crash : IPluginFunction
{
    public string Name => "crash";
    public JsonNode? Invoke(JsonObject args, CancellationToken ct) { Environment.Exit(99); return null; }
}

public sealed class Throws : IPluginFunction
{
    public string Name => "throws";
    public JsonNode? Invoke(JsonObject args, CancellationToken ct) => throw new InvalidCastException("boom");
}

public sealed class Big : IPluginFunction
{
    public string Name => "big";
    public JsonNode? Invoke(JsonObject args, CancellationToken ct) => JsonValue.Create(new string('x', 3_000_000));
}

public sealed class Chatty : IPluginFunction
{
    public string Name => "chatty";
    public JsonNode? Invoke(JsonObject args, CancellationToken ct) { Console.WriteLine("this must not break the protocol"); return JsonValue.Create("ok"); }
}
