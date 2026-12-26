using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using HudHud360.Core.Common;
using Microsoft.Extensions.Logging;

namespace HudHud360.Engines.Plugins;

/// <summary>What the action engine may ask of plugins: invoke a named function with JSON args. Nothing else.</summary>
public interface IPluginInvoker
{
    Task<JsonNode?> InvokeAsync(string pluginId, string function, JsonObject args, CancellationToken ct = default);
}

/// <summary>Owns one isolated host process per allowed code plugin. Verifies the assembly hash before every (re)start.</summary>
public sealed class PluginRuntime(Platform.PlatformService platform, PluginHostOptions? options = null, ILogger? log = null) : IPluginInvoker, IDisposable
{
    private readonly ConcurrentDictionary<string, (IsolatedPluginProcess Proc, string Sha)> _procs = new();

    public Task<JsonNode?> InvokeAsync(string pluginId, string function, JsonObject args, CancellationToken ct = default) =>
        platform.Engine.InvokeAsync("plugins",null,()=>CallAsync(pluginId,function,args,ct));
    private async Task<JsonNode?> CallAsync(string pluginId, string function, JsonObject args, CancellationToken ct)
    {
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct,platform.Engine.Shutdown);
        cancel.Token.ThrowIfCancellationRequested();
        var e = platform.PluginsCore().FirstOrDefault(p => p.Id == pluginId) ?? throw new HudHudException(ErrorCategory.NotFound, "الإضافة غير موجودة.");
        if (!e.Enabled) throw new HudHudException(ErrorCategory.Validation, $"الإضافة «{e.Name}» معطلة.");
        if (e.CodeTrust != Data.Platform.PluginTrust.Isolated)
            throw new PermissionDeniedException($"تشغيل كود الإضافة «{e.Name}» غير مسموح. يجب على المسؤول السماح بتشغيلها معزولة من مدير الأنظمة ← الإضافات.");
        var path = platform.PluginAssemblyPath(e) ?? throw new HudHudException(ErrorCategory.NotFound, "الإضافة لا تحتوي على كود.");
        var sha = Sha256(path);
        if (!string.Equals(sha, e.CodeSha256, StringComparison.OrdinalIgnoreCase))
        {
            Stop(pluginId);
            throw new HudHudException(ErrorCategory.Security, $"ملف كود الإضافة «{e.Name}» تغيّر بعد التثبيت (البصمة لا تطابق). أعد تثبيتها.");
        }
        var entry = _procs.AddOrUpdate(pluginId, _ => (new IsolatedPluginProcess(path, options, log), sha),
            (_, old) => old.Sha == sha ? old : Replace(old, path, sha));
        return await entry.Proc.InvokeAsync(function, args, cancel.Token).ConfigureAwait(false);
    }

    private (IsolatedPluginProcess, string) Replace((IsolatedPluginProcess Proc, string Sha) old, string path, string sha)
    {
        old.Proc.Dispose();
        return (new IsolatedPluginProcess(path, options, log), sha);
    }

    public void Stop(string pluginId) { if (_procs.TryRemove(pluginId, out var p)) p.Proc.Dispose(); }

    public static string Sha256(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f));
    }

    public void Dispose() { foreach (var id in _procs.Keys.ToList()) Stop(id); }
}
