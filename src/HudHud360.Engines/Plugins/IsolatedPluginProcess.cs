using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using HudHud360.Core.Common;
using Microsoft.Extensions.Logging;

namespace HudHud360.Engines.Plugins;

public sealed class PluginHostOptions
{
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(20);
    public int MaxResponseChars { get; init; } = 1_000_000;
    public long MaxMemoryBytes { get; init; } = 256L * 1024 * 1024;
    /// <summary>Folder containing HudHud360.PluginHost(.exe|.dll). Defaults to the application folder.</summary>
    public string HostFolder { get; init; } = AppContext.BaseDirectory;
    /// <summary>Parent of the empty per-process working folders.</summary>
    public string SandboxRoot { get; init; } = Path.Combine(Path.GetTempPath(), "HudHud360-plugins");
}

/// <summary>
/// Runs one code plugin in a separate HudHud360.PluginHost process and talks to it over a line-based JSON protocol.
/// Isolation provided: separate address space (no access to sessions, decrypted secrets or open DB connections), no callback
/// channel, cleared environment, empty working folder, per-call timeout, response size limit, memory limit, kill on
/// hang/crash with automatic restart; on Windows additionally a Job object (memory cap, no child processes, kill-on-close).
/// NOT provided: an OS file-system sandbox — the host runs under the same Windows user. See docs/Security-Report.md.
/// </summary>
public sealed class IsolatedPluginProcess(string pluginAssemblyPath, PluginHostOptions? options = null, ILogger? log = null) : IDisposable
{
    private readonly PluginHostOptions _o = options ?? new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _p;
    private StreamReader? _out;
    private string? _sandbox;
    private WindowsJob? _job;
    private long _nextId;

    public int? ProcessId => _p is { HasExited: false } p ? p.Id : null;
    public int Restarts { get; private set; }

    public async Task<List<(string Name, string? Description)>> ListAsync(CancellationToken ct = default)
    {
        var r = await CallAsync(new JsonObject { ["op"] = "list" }, ct).ConfigureAwait(false);
        return (r as JsonArray ?? []).OfType<JsonObject>().Select(o => (o["name"]?.GetValue<string>() ?? "", o["description"]?.GetValue<string>())).ToList();
    }

    public Task<JsonNode?> InvokeAsync(string function, JsonObject args, CancellationToken ct = default) =>
        CallAsync(new JsonObject { ["op"] = "invoke", ["fn"] = function, ["args"] = args }, ct);

    private async Task<JsonNode?> CallAsync(JsonObject req, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureStartedAsync(ct).ConfigureAwait(false);
            var id = ++_nextId;
            req["id"] = id;
            var line = req.ToJsonString();
            if (line.Length > _o.MaxResponseChars) throw new HudHudException(ErrorCategory.Validation, "مدخلات الإضافة أكبر من الحد المسموح.");
            await _p!.StandardInput.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await _p.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            var resp = await ReadResponseAsync(_o.CallTimeout, ct).ConfigureAwait(false);
            if (resp["id"]?.GetValue<long>() != id) { Kill("رد غير متطابق"); throw new HudHudException(ErrorCategory.Unexpected, "رد غير متوقع من عملية الإضافة."); }
            if (resp["ok"]?.GetValue<bool>() != true) throw new HudHudException(ErrorCategory.Validation, resp["error"]?.GetValue<string>() ?? "فشلت دالة الإضافة.");
            return resp["result"]?.DeepClone();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            Kill("اتصال منقطع");
            throw;
        }
        finally { _gate.Release(); }
    }

    private async Task EnsureStartedAsync(CancellationToken ct)
    {
        if (!_invalid && _p is { HasExited: false }) return;
        if (_p is not null) { Restarts++; Cleanup(); }
        if (!File.Exists(pluginAssemblyPath)) throw new HudHudException(ErrorCategory.NotFound, "ملف كود الإضافة غير موجود.");
        var (file, prefix) = PluginHostLocator.Find(_o.HostFolder);
        _sandbox = Path.Combine(_o.SandboxRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sandbox);
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _sandbox,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false), StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (var a in prefix) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("--assembly"); psi.ArgumentList.Add(Path.GetFullPath(pluginAssemblyPath));
        // clean environment: nothing from the application's environment leaks to plugin code
        psi.Environment.Clear();
        foreach (var keep in new[] { "SystemRoot", "windir", "DOTNET_ROOT" })
            if (Environment.GetEnvironmentVariable(keep) is { } v) psi.Environment[keep] = v;
        psi.Environment["TEMP"] = psi.Environment["TMP"] = psi.Environment["TMPDIR"] = psi.Environment["HOME"] = _sandbox;
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        // no diagnostics IPC: blocks debugger/profiler attach and EventPipe sockets in the sandbox
        psi.Environment["DOTNET_EnableDiagnostics"] = "0";

        var p = Process.Start(psi) ?? throw new HudHudException(ErrorCategory.Unexpected, "تعذر تشغيل عملية الإضافة المعزولة.");
        _invalid = false;
        _p = p;
        if (OperatingSystem.IsWindows()) _job = WindowsJob.TryCreate(p, _o.MaxMemoryBytes, log);
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) log?.LogWarning("plugin stderr: {Line}", e.Data.Length > 500 ? e.Data[..500] : e.Data); };
        p.BeginErrorReadLine();
        _out = p.StandardOutput;
        var ready = await ReadResponseAsync(_o.StartTimeout, ct).ConfigureAwait(false);
        if (ready["ok"]?.GetValue<bool>() != true)
        {
            var err = ready["error"]?.GetValue<string>() ?? "فشل بدء عملية الإضافة.";
            Kill("فشل البدء");
            throw new HudHudException(ErrorCategory.Validation, err);
        }
    }

    /// <summary>Reads one line with a size cap, a timeout and a memory watchdog. Any violation kills the process.</summary>
    private async Task<JsonObject> ReadResponseAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var sb = new StringBuilder();
        var buf = new char[1];
        var watch = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    _p!.Refresh();
                    if (!_p.HasExited && _p.WorkingSet64 > _o.MaxMemoryBytes) { Kill("تجاوز حد الذاكرة"); return true; }
                }
                catch (InvalidOperationException) { return false; }
                try { await Task.Delay(100, cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return false; }
            }
            return false;
        }, CancellationToken.None);
        try
        {
            while (true)
            {
                int n;
                try { n = await _out!.ReadAsync(buf.AsMemory(), cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    Kill("انتهت المهلة");
                    throw new HudHudException(ErrorCategory.Validation, $"تجاوزت الإضافة المهلة المسموحة ({timeout.TotalSeconds:0.#} ث) وتم إيقاف عمليتها.");
                }
                if (n == 0)
                {
                    var memKilled = watch.IsCompleted && watch.Result;
                    Kill("انتهت العملية");
                    throw new HudHudException(ErrorCategory.Validation, memKilled ? "تجاوزت الإضافة حد الذاكرة وتم إيقافها." : "توقفت عملية الإضافة بشكل غير متوقع.");
                }
                if (buf[0] == '\n') break;
                if (buf[0] != '\r') sb.Append(buf[0]);
                if (sb.Length > _o.MaxResponseChars)
                {
                    Kill("رد كبير");
                    throw new HudHudException(ErrorCategory.Validation, "رد الإضافة أكبر من الحد المسموح وتم إيقافها.");
                }
            }
        }
        finally { await cts.CancelAsync().ConfigureAwait(false); }
        try { return JsonNode.Parse(sb.ToString()) as JsonObject ?? throw new HudHudException(ErrorCategory.Validation, "رد غير صالح من الإضافة."); }
        catch (global::System.Text.Json.JsonException) { Kill("رد غير صالح"); throw new HudHudException(ErrorCategory.Validation, "رد غير صالح من الإضافة."); }
    }

    private volatile bool _invalid;
    private void Kill(string reason)
    {
        _invalid = true;
        log?.LogWarning("Stopping plugin host for {Plugin}: {Reason}", Path.GetFileName(pluginAssemblyPath), reason);
        try { if (_p is { HasExited: false }) _p.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* already exited */ }
        catch (global::System.ComponentModel.Win32Exception ex) { log?.LogWarning(ex, "Kill failed"); }
    }

    private void Cleanup()
    {
        Kill("إعادة تشغيل/إغلاق");
        try { _p?.WaitForExit(2000); } catch (InvalidOperationException) { /* never started */ }
        _p?.Dispose(); _p = null; _out = null;
        _job?.Dispose(); _job = null;
        if (_sandbox is not null)
        {
            try { Directory.Delete(_sandbox, true); }
            catch (IOException ex) { log?.LogDebug(ex, "sandbox cleanup"); }
            catch (UnauthorizedAccessException ex) { log?.LogDebug(ex, "sandbox cleanup"); }
            _sandbox = null;
        }
    }

    public void Dispose() { Cleanup(); _gate.Dispose(); }
}

public static class PluginHostLocator
{
    public static (string File, string[] PrefixArgs) Find(string folder)
    {
        var exe = Path.Combine(folder, "HudHud360.PluginHost.exe");
        if (OperatingSystem.IsWindows() && File.Exists(exe)) return (exe, []);
        var unixHost = Path.Combine(folder, "HudHud360.PluginHost");
        var dll = Path.Combine(folder, "HudHud360.PluginHost.dll");
        if (!File.Exists(dll)) throw new HudHudException(ErrorCategory.NotFound, "مضيف الإضافات المعزول (HudHud360.PluginHost) غير موجود في مجلد البرنامج.");
        if (!OperatingSystem.IsWindows() && File.Exists(unixHost) && File.Exists(Path.Combine(folder, "libhostfxr.so"))) return (unixHost, []);
        var current = Environment.ProcessPath;
        var dotnet = current is not null && Path.GetFileNameWithoutExtension(current).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? current
            : Environment.GetEnvironmentVariable("DOTNET_ROOT") is { } root ? Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet") : "dotnet";
        return (dotnet, ["exec", dll]);
    }
}

/// <summary>Windows Job object: kill-on-close, process memory cap, one active process (no child processes).</summary>
internal sealed class WindowsJob : IDisposable
{
    private nint _h;
    private WindowsJob(nint h) => _h = h;

    public static WindowsJob? TryCreate(Process p, long maxMemory, ILogger? log)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var h = CreateJobObjectW(0, null);
        if (h == 0) { log?.LogWarning("CreateJobObject failed: {Err}", Marshal.GetLastWin32Error()); return null; }
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_PROCESS_MEMORY | JOB_OBJECT_LIMIT_ACTIVE_PROCESS | JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION,
                ActiveProcessLimit = 1
            },
            ProcessMemoryLimit = (nuint)maxMemory
        };
        var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            if (!SetInformationJobObject(h, 9 /* JobObjectExtendedLimitInformation */, ptr, (uint)size) || !AssignProcessToJobObject(h, p.Handle))
            {
                log?.LogWarning("Job object setup failed: {Err}", Marshal.GetLastWin32Error());
                CloseHandle(h);
                return null;
            }
        }
        finally { Marshal.FreeHGlobal(ptr); }
        return new WindowsJob(h);
    }

    public void Dispose() { if (_h != 0) { CloseHandle(_h); _h = 0; } }

    private const uint JOB_OBJECT_LIMIT_ACTIVE_PROCESS = 0x8, JOB_OBJECT_LIMIT_PROCESS_MEMORY = 0x100,
        JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION = 0x400, JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS { public ulong A, B, C, D, E, F; }
    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern nint CreateJobObjectW(nint attrs, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(nint job, int infoClass, nint info, uint len);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(nint h);
}
