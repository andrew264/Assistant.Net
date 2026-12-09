using Assistant.Net.Data.Entities;
using Assistant.Net.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Assistant.Net.Data;

public class AssistantDbContext(DbContextOptions<AssistantDbContext> options) : DbContext(options)
{
    public DbSet<UserEntity> Users { get; set; }
    public DbSet<GuildEntity> Guilds { get; set; }
    public DbSet<TrackEntity> Tracks { get; set; }
    public DbSet<PlayHistoryEntity> PlayHistories { get; set; }
    public DbSet<PlaylistEntity> Playlists { get; set; }
    public DbSet<PlaylistItemEntity> PlaylistItems { get; set; }
    public DbSet<GameStatEntity> GameStats { get; set; }
    public DbSet<ReminderEntity> Reminders { get; set; }
    public DbSet<PendingMessageDeletion> PendingMessageDeletions { get; set; }
    public DbSet<StarredMessageEntity> StarredMessages { get; set; }
    public DbSet<DmRelayMappingEntity> DmRelayMappings { get; set; }
    public DbSet<TunnelEntity> Tunnels { get; set; }
    public DbSet<TunnelMessageMappingEntity> TunnelMessageMappings { get; set; }

    public DbSet<BotSettingsEntity> BotSettings { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasPostgresExtension("pg_trgm");
        modelBuilder.HasPostgresEnum<GameType>();

        modelBuilder.Entity<BotSettingsEntity>(e =>
        {
            e.Property(x => x.Key).HasConversion<string>().HasMaxLength(100);
            e.Property(x => x.Value).HasColumnType("jsonb");
        });

        modelBuilder.Entity<UserEntity>(e => e.HasIndex(x => x.DmRelayChannelId).IsUnique()
            .HasFilter("\"DmRelayChannelId\" IS NOT NULL"));
        modelBuilder.Entity<GuildEntity>(e =>
        {
            e.Property(x => x.Version).IsRowVersion();
            e.ComplexProperty(x => x.Music);
            e.ComplexProperty(x => x.Starboard, b => b.ToJson());
            e.ComplexProperty(x => x.Logging, b => b.ToJson());
        });
        modelBuilder.Entity<TrackEntity>(e =>
        {
            e.HasIndex(x => x.Uri).IsUnique();
            e.HasIndex(x => x.Title).HasMethod("gin").HasOperators("gin_trgm_ops");
        });
        modelBuilder.Entity<PlayHistoryEntity>(e =>
        {
            e.HasIndex(x => new { x.GuildId, x.TrackId });
            e.HasIndex(x => new { x.GuildId, x.RequestedBy, x.TrackId });
            e.HasOne(x => x.Track).WithMany().HasForeignKey(x => x.TrackId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PlaylistEntity>(e => { e.HasIndex(x => new { x.UserId, x.GuildId, x.Name }).IsUnique(); });
        modelBuilder.Entity<PlaylistItemEntity>(e =>
        {
            e.HasOne(x => x.Playlist).WithMany(p => p.Items).HasForeignKey(x => x.PlaylistId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Track).WithMany().HasForeignKey(x => x.TrackId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.PlaylistId, x.Position });
        });
        modelBuilder.Entity<GameStatEntity>(e =>
        {
            e.ComplexProperty(x => x.Record);
            e.HasIndex(x => new { x.GuildId, x.GameType, x.Record.Elo }).IsDescending(false, false, true)
                .IncludeProperties(x => new { x.UserId, x.Record.Wins, x.Record.Losses, x.Record.Ties });
        });
        modelBuilder.Entity<ReminderEntity>(e =>
        {
            e.ComplexProperty(x => x.Schedule);
            e.Property(x => x.Schedule.Recurrence).HasMaxLength(50);
            e.HasQueryFilter("ActiveOnly", x => x.Schedule.IsActive);
            e.HasIndex(x => x.Schedule.TriggerTime).HasFilter("\"Schedule_IsActive\" = true")
                .IncludeProperties(x => x.Id);
            e.HasIndex(x => x.CreatorId);
            e.HasIndex(x => x.TargetUserId);
        });
        modelBuilder.Entity<StarredMessageEntity>(e =>
        {
            e.Property(x => x.Version).IsRowVersion();
            e.HasIndex(x => new { x.GuildId, x.OriginalMessageId }).IsUnique();
        });
        modelBuilder.Entity<PendingMessageDeletion>(e =>
        {
            e.HasKey(x => x.MessageId);
            e.Property(x => x.MessageId).ValueGeneratedNever();
            e.HasIndex(x => new { x.NextAttemptAt, x.MessageId });
        });
        modelBuilder.Entity<DmRelayMappingEntity>(e => { e.HasIndex(x => x.RelayMessageId); });
        modelBuilder.Entity<TunnelEntity>(e =>
        {
            e.ComplexCollection(x => x.Endpoints, b => b.ToJson());
            e.HasIndex("Endpoints").HasMethod("gin").HasOperators("jsonb_path_ops");
        });
        modelBuilder.Entity<TunnelMessageMappingEntity>(e =>
        {
            e.HasIndex(x => new { x.TunnelId, x.MessageId });
            e.HasIndex(x => new { x.TunnelId, x.OriginMessageId });
            e.HasIndex(x => x.CreatedAt);
            e.HasOne(x => x.Tunnel).WithMany().HasForeignKey(x => x.TunnelId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}