using LittleSister.Core.Cameras;
using LittleSister.Core.Events;
using LittleSister.Core.Recording;
using LittleSister.Core.Security;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace LittleSister.Infrastructure.Data;

/// <summary>Zentraler Datenbankkontext inklusive der Identity-Tabellen.</summary>
public sealed class LittleSisterDbContext(DbContextOptions<LittleSisterDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<SystemSettings> SystemSettings => Set<SystemSettings>();
    public DbSet<Camera> Cameras => Set<Camera>();
    public DbSet<CameraGroup> CameraGroups => Set<CameraGroup>();
    public DbSet<Segment> Segments => Set<Segment>();
    public DbSet<CameraEvent> Events => Set<CameraEvent>();
    public DbSet<AiDetection> AiDetections => Set<AiDetection>();
    public DbSet<UserCameraLimit> UserCameraLimits => Set<UserCameraLimit>();
    public DbSet<UserMutedCamera> UserMutedCameras => Set<UserMutedCamera>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<SystemSettings>(e =>
        {
            e.ToTable("SystemSettings");
            e.Property(s => s.Id).ValueGeneratedNever();
            e.Property(s => s.Language).HasMaxLength(10);
            e.Property(s => s.TimeZoneId).HasMaxLength(100);
            e.Property(s => s.RecordingsPath).HasMaxLength(1000);
            e.Property(s => s.MinFreeGb).HasDefaultValue(10.0);
            e.Property(s => s.AiModelId).HasMaxLength(100);
            e.Property(s => s.AiDevice).HasMaxLength(20);
            e.Property(s => s.AiEngine).HasMaxLength(20);
            e.Property(s => s.AiExternalUrl).HasMaxLength(500);
            e.Property(s => s.AiExternalModel).HasMaxLength(200);
            e.Property(s => s.SmtpHost).HasMaxLength(255);
            e.Property(s => s.SmtpSecurity).HasMaxLength(20);
            e.Property(s => s.SmtpUsername).HasMaxLength(200);
            e.Property(s => s.MailFrom).HasMaxLength(254);
        });

        builder.Entity<Camera>(e =>
        {
            e.ToTable("Cameras");
            e.Property(c => c.Name).HasMaxLength(100);
            e.Property(c => c.MainStreamUrl).HasMaxLength(1000);
            e.Property(c => c.SubStreamUrl).HasMaxLength(1000);
            e.Property(c => c.Username).HasMaxLength(200);
            e.Property(c => c.OnvifAddress).HasMaxLength(1000);
            e.Property(c => c.Manufacturer).HasMaxLength(200);
            e.Property(c => c.Model).HasMaxLength(200);
            e.Ignore(c => c.QuotaBytes);
            e.Ignore(c => c.RecordingEnabled);
            // Als Text, damit die Datenbank lesbar bleibt
            e.Property(c => c.RecordingMode).HasConversion<string>().HasMaxLength(20);
            e.Property(c => c.MotionDetection).HasConversion<string>().HasMaxLength(20);
            e.Property(c => c.MotionZones).HasMaxLength(MotionZones.Cells);
            e.Property(c => c.AiObjects).HasMaxLength(2000);
            e.Property(c => c.OnvifObjects).HasMaxLength(200);
            e.Property(c => c.AiSensitivity).HasConversion<string>().HasMaxLength(20);
            e.Property(c => c.TileSize).HasConversion<string>().HasMaxLength(20);
            // Gruppe gelöscht: Kamera bleibt, nur eben ohne Gruppe
            e.HasOne<CameraGroup>().WithMany().HasForeignKey(c => c.GroupId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<CameraGroup>(e =>
        {
            e.ToTable("CameraGroups");
            e.Property(g => g.Name).HasMaxLength(CameraGroup.MaxNameLength);
        });

        builder.Entity<Segment>(e =>
        {
            e.ToTable("Segments");
            e.Property(s => s.RelativePath).HasMaxLength(500);
            e.Property(s => s.StorageRoot).HasMaxLength(1000);
            e.Ignore(s => s.FullPath);
            // Ringspeicher und Zeitleiste suchen immer je Kamera nach Zeit
            e.HasIndex(s => new { s.CameraId, s.StartUtc });
            e.HasIndex(s => s.StartUtc);
            e.HasOne<Camera>().WithMany().HasForeignKey(s => s.CameraId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CameraEvent>(e =>
        {
            e.ToTable("Events");
            e.Property(x => x.Kind).HasMaxLength(50);
            e.Property(x => x.Objects).HasMaxLength(500);
            e.HasIndex(x => new { x.CameraId, x.StartUtc });
            e.HasOne<Camera>().WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<AiDetection>(e =>
        {
            e.ToTable("AiDetections");
            e.Property(x => x.Label).HasMaxLength(50);
            // Wiedergabe und Ringspeicher suchen je Kamera nach Zeit
            e.HasIndex(x => new { x.CameraId, x.TimeUtc });
            e.HasOne<Camera>().WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UserCameraLimit>(e =>
        {
            e.ToTable("UserCameraLimits");
            e.HasKey(l => new { l.UserId, l.CameraId });
            e.HasOne<AppUser>().WithMany().HasForeignKey(l => l.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Camera>().WithMany().HasForeignKey(l => l.CameraId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UserMutedCamera>(e =>
        {
            e.ToTable("UserMutedCameras");
            e.HasKey(m => new { m.UserId, m.CameraId });
            e.HasOne<AppUser>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Camera>().WithMany().HasForeignKey(m => m.CameraId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite kann DateTimeOffset nicht sortieren; daher als UTC-Ticks speichern
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
    }
}
