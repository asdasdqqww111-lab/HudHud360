using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;
using HudHud360.Engines;
using HudHud360.Engines.Design;
using HudHud360.Domain.Security;
using HudHud360.Engines.Platform;
using HudHud360.Engines.Security;
using HudHud360.Reporting;
using HudHud360.Security;

namespace HudHud360.Tests;

/// <summary>Isolated platform root in a temp folder with a key-file protector (DPAPI is Windows-only).</summary>
public sealed class TestEnv : IDisposable
{
    public const string AdminPassword = "Admin@12345";
    public string Root { get; }
    public PlatformService Platform { get; }
    /// <summary>Platform owner account created by the first-run setup (user "owner", password <see cref="AdminPassword"/>).</summary>
    public const string OwnerName = "owner";
    public PlatformSession PlatformAdmin { get; }
    private readonly List<SystemServices> _open = [];

    static TestEnv() => PasswordHasher.Iterations = 1000;

    public TestEnv()
    {
        Root = Path.Combine(Path.GetTempPath(), "hh360tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Platform = new PlatformService(new PlatformPaths(Root), new KeyFileProtector(Path.Combine(Root, "keys", "test.key")));
        PlatformAdmin = Platform.Security.SetupFirstAdmin(OwnerName, "مالك المنصة", AdminPassword);
        Platform.Security.Reauthenticate(PlatformAdmin, AdminPassword);   // tests act as an administrator who just confirmed the password
    }

    public (SystemInfo Info, SystemServices Sys, UserSession Admin) NewSystem(string name = "نظام اختبار", string? template = null)
    {
        var info = Platform.CreateSystem(PlatformAdmin, new NewSystemRequest { Name = name, TemplateId = template, AdminUserName = "admin", AdminPassword = AdminPassword });
        var (sys, admin) = Open(info.SystemId);
        return (info, sys, admin);
    }

    /// <summary>Opens a system as the platform administrator (the only identity with design rights).</summary>
    public (SystemServices Sys, UserSession Admin) Open(string systemId) => Open(systemId, PlatformAdmin);

    /// <summary>Opens a system through the platform for any platform session (assignment enforced).</summary>
    public (SystemServices Sys, UserSession Admin) Open(string systemId, PlatformSession who)
    {
        SystemServices? sys = null;
        sys = Platform.Open(who, systemId, new ExportService(() => sys!));
        _open.Add(sys);
        return (sys, Platform.Security.IssueSystemSession(who, sys));
    }

    /// <summary>Creates a platform (non-admin) account and signs it in. Password changes on first login are skipped for tests.</summary>
    public PlatformSession NewPlatformUser(string userName, bool admin = false)
    {
        Platform.Security.CreateAccount(PlatformAdmin, new PlatformAccount { UserName = userName, DisplayName = userName, IsPlatformAdmin = admin }, "User@12345", mustChangePassword: false);
        return Platform.Security.Login(userName, "User@12345");
    }

    public void Close(SystemServices sys)
    {
        _open.Remove(sys);
        sys.Dispose();
        Data.Sqlite.SqliteDb.ReleaseAll();
    }

    /// <summary>Adds a Customers table (Name*, Phone, Balance money, Status choice, Secret) and saves the design.</summary>
    public static TableDef AddCustomers(SystemServices sys, UserSession s)
    {
        var d = sys.Context.CloneDesign();
        var t = DesignOps.AddTable(d, "العملاء", "Customers");
        DesignOps.AddField(d, t, "الهاتف", FieldType.Phone, name: "Phone");
        DesignOps.AddField(d, t, "الرصيد", FieldType.Money, name: "Balance");
        DesignOps.AddField(d, t, "الحالة", FieldType.SingleChoice, name: "Status", choices: ["نشط", "موقوف"]);
        DesignOps.AddField(d, t, "الرقم السري", FieldType.Secret, name: "Pin");
        DesignOps.Scaffold(d, t);
        sys.Context.SaveDesign(d, s);
        return sys.Context.Design.Table("Customers")!;
    }

    public void Dispose()
    {
        foreach (var s in _open.ToList()) Close(s);
        Data.Sqlite.SqliteDb.ReleaseAll();
        try { Directory.Delete(Root, true); }
        catch (IOException ex) { Console.Error.WriteLine($"تعذر حذف مجلد الاختبار المؤقت: {ex.Message}"); }
        catch (UnauthorizedAccessException ex) { Console.Error.WriteLine($"تعذر حذف مجلد الاختبار المؤقت: {ex.Message}"); }
    }
}
