using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HudHud360.PluginSdk;

namespace HudHud360.PluginHost;

/// <summary>
/// Isolated plugin host. Started by HudHud 360 as a separate process per plugin with a clean environment and an empty
/// working folder. Protocol: one JSON object per line on stdin/stdout.
///   request : {"id":1,"op":"list"} | {"id":2,"op":"invoke","fn":"name","args":{...}}
///   response: {"id":1,"ok":true,"result":...} | {"id":2,"ok":false,"error":"..."}
/// There is no callback channel: a plugin cannot ask the application for data.
/// </summary>
public static class Program
{
    public const int MaxRequestChars = 1_000_000;

    public static int Main(string[] args)
    {
        Console.InputEncoding = Encoding.UTF8;
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        // anything a plugin writes with Console.Write must not corrupt the protocol stream
        Console.SetOut(TextWriter.Null);
        var assemblyPath = args.Length == 2 && args[0] == "--assembly" ? Path.GetFullPath(args[1]) : null;
        if (assemblyPath is null || !File.Exists(assemblyPath))
        {
            stdout.WriteLine(Fail(0, "usage: HudHud360.PluginHost --assembly <plugin.dll>"));
            return 2;
        }

        Dictionary<string, IPluginFunction> functions;
        try { functions = Load(assemblyPath); }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or ReflectionTypeLoadException or InvalidOperationException or MissingMethodException or TargetInvocationException)
        {
            stdout.WriteLine(Fail(0, "تعذر تحميل الإضافة: " + ex.Message));
            return 3;
        }
        stdout.WriteLine(new JsonObject { ["id"] = 0, ["ok"] = true, ["result"] = "ready" }.ToJsonString());

        var stdin = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        while (stdin.ReadLine() is { } line)
        {
            if (line.Length > MaxRequestChars) { stdout.WriteLine(Fail(-1, "الطلب أكبر من الحد المسموح.")); continue; }
            stdout.WriteLine(Handle(line, functions));
        }
        return 0;
    }

    public static string Handle(string line, IReadOnlyDictionary<string, IPluginFunction> functions)
    {
        long id = -1;
        try
        {
            var req = JsonNode.Parse(line)?.AsObject() ?? throw new JsonException("empty");
            id = req["id"]?.GetValue<long>() ?? -1;
            switch (req["op"]?.GetValue<string>())
            {
                case "list":
                    var list = new JsonArray();
                    foreach (var f in functions.Values.OrderBy(f => f.Name)) list.Add(new JsonObject { ["name"] = f.Name, ["description"] = f.Description });
                    return Ok(id, list);
                case "invoke":
                    var name = req["fn"]?.GetValue<string>() ?? "";
                    if (!functions.TryGetValue(name, out var fn)) return Fail(id, $"الدالة «{name}» غير موجودة في الإضافة.");
                    var fnArgs = req["args"] as JsonObject ?? [];
                    var result = fn.Invoke((JsonObject)fnArgs.DeepClone(), CancellationToken.None);
                    return Ok(id, result?.DeepClone());
                default:
                    return Fail(id, "عملية غير معروفة.");
            }
        }
        catch (PluginFunctionException ex) { return Fail(id, ex.Message); }
        catch (JsonException ex) { return Fail(id, "طلب غير صالح: " + ex.Message); }
        catch (InvalidOperationException ex) { return Fail(id, "طلب غير صالح: " + ex.Message); }
        // plugin code is untrusted: any exception it throws becomes an error response instead of killing the host
        catch (Exception ex) when (ex is not OutOfMemoryException) { return Fail(id, $"خطأ في الإضافة: {ex.GetType().Name}: {ex.Message}"); }
    }

    private static Dictionary<string, IPluginFunction> Load(string path)
    {
        var alc = new PluginLoadContext(path);
        var asm = alc.LoadFromAssemblyPath(path);
        var map = new Dictionary<string, IPluginFunction>(StringComparer.Ordinal);
        foreach (var t in asm.GetExportedTypes().Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IPluginFunction).IsAssignableFrom(t)))
        {
            var f = (IPluginFunction)(Activator.CreateInstance(t) ?? throw new InvalidOperationException(t.FullName));
            if (string.IsNullOrWhiteSpace(f.Name) || !f.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.')) throw new InvalidOperationException($"اسم دالة غير صالح في {t.FullName}");
            map[f.Name] = f;
        }
        if (map.Count == 0) throw new InvalidOperationException("لا تحتوي الإضافة على أي دالة (IPluginFunction).");
        return map;
    }

    private static string Ok(long id, JsonNode? result) => new JsonObject { ["id"] = id, ["ok"] = true, ["result"] = result }.ToJsonString();
    private static string Fail(long id, string error) => new JsonObject { ["id"] = id, ["ok"] = false, ["error"] = error }.ToJsonString();

    /// <summary>Resolves the plugin's own dependencies from its folder; the SDK is shared with the host so the interface type matches.</summary>
    private sealed class PluginLoadContext(string mainPath) : AssemblyLoadContext("plugin", isCollectible: false)
    {
        private readonly AssemblyDependencyResolver _resolver = new(mainPath);
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == typeof(IPluginFunction).Assembly.GetName().Name) return null;
            return _resolver.ResolveAssemblyToPath(name) is { } p ? LoadFromAssemblyPath(p) : null;
        }
    }
}
