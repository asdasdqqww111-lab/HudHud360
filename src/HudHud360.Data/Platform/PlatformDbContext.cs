using Microsoft.EntityFrameworkCore;

namespace HudHud360.Data.Platform;

/// <summary>EF Core context for the static platform entities stored in HudHud360.Platform.db.</summary>
public sealed class PlatformDbContext(DbContextOptions<PlatformDbContext> options) : DbContext(options)
{
    public DbSet<SystemEntry> Systems => Set<SystemEntry>();
    public DbSet<PlatformSetting> Settings => Set<PlatformSetting>();
    public DbSet<TemplateEntry> Templates => Set<TemplateEntry>();
    public DbSet<HiddenTemplateEntry> HiddenTemplates => Set<HiddenTemplateEntry>();
    public DbSet<BlockLibraryEntry> BlockLibrary => Set<BlockLibraryEntry>();
    public DbSet<PlatformEvent> Events => Set<PlatformEvent>();
    public DbSet<BackupRecord> Backups => Set<BackupRecord>();
    public DbSet<PluginEntry> Plugins => Set<PluginEntry>();
    public DbSet<PlatformNotification> Notifications => Set<PlatformNotification>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<SystemEntry>(e => { e.ToTable("systems"); e.HasKey(x => x.SystemId); });
        b.Entity<PlatformSetting>(e => { e.ToTable("settings"); e.HasKey(x => x.Key); });
        b.Entity<TemplateEntry>(e => { e.ToTable("templates"); e.HasKey(x => x.Id); });
        b.Entity<HiddenTemplateEntry>(e => { e.ToTable("hidden_templates"); e.HasKey(x => x.TemplateId); });
        b.Entity<BlockLibraryEntry>(e => { e.ToTable("block_library"); e.HasKey(x => x.Id); });
        b.Entity<PlatformEvent>(e => { e.ToTable("events"); e.HasKey(x => x.Id); });
        b.Entity<BackupRecord>(e => { e.ToTable("backups"); e.HasKey(x => x.Id); });
        b.Entity<PluginEntry>(e => { e.ToTable("plugins"); e.HasKey(x => x.Id); });
        b.Entity<PlatformNotification>(e => { e.ToTable("notifications"); e.HasKey(x => x.Id); });
    }

    public static PlatformDbContext Create(string dbPath)
    {
        var opts = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseSqlite($"Data Source={dbPath};Pooling=True;Default Timeout=30")
            .Options;
        return new PlatformDbContext(opts);
    }
}
