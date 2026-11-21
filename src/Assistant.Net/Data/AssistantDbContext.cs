using Assistant.Net.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Assistant.Net.Data;

public class AssistantDbContext(DbContextOptions<AssistantDbContext> options) : DbContext(options)
{
    public DbSet<UserEntity> Users { get; set; }
    public DbSet<GuildEntity> Guilds { get; set; }

    public DbSet<TrackEntity> Tracks { get; set; }
    public DbSet<GuildMusicSettingsEntity> GuildMusicSettings { get; set; }
    public DbSet<PlayHistoryEntity> PlayHistories { get; set; }
    public DbSet<PlaylistEntity> Playlists { get; set; }
    public DbSet<PlaylistItemEntity> PlaylistItems { get; set; }
    public DbSet<LogSettingsEntity> LogSettings { get; set; }

    public DbSet<GameStatEntity> GameStats { get; set; }

    public DbSet<ReminderEntity> Reminders { get; set; }

    public DbSet<StarboardConfigEntity> StarboardConfigs { get; set; }
    public DbSet<StarredMessageEntity> StarredMessages { get; set; }
    public DbSet<StarVoteEntity> StarVotes { get; set; }

    public DbSet<DmRelayChannelEntity> DmRelayChannels { get; set; }
    public DbSet<DmRelayMappingEntity> DmRelayMappings { get; set; }

    public DbSet<TunnelEntity> Tunnels { get; set; }
    public DbSet<TunnelEndpointEntity> TunnelEndpoints { get; set; }
    public DbSet<TunnelMessageMappingEntity> TunnelMessageMappings { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasPostgresExtension("pg_trgm");

        modelBuilder.Entity<UserEntity>(entity => { entity.Property(e => e.Id); });
        modelBuilder.Entity<GuildEntity>(entity => { entity.Property(e => e.Id); });

        modelBuilder.Entity<TrackEntity>(entity =>
        {
            entity.HasIndex(e => e.Uri).IsUnique();
            entity.HasIndex(e => e.Title)
                .HasMethod("gin")
                .HasOperators("gin_trgm_ops");
        });

        modelBuilder.Entity<GuildMusicSettingsEntity>(entity => { entity.Property(e => e.GuildId); });

        modelBuilder.Entity<LogSettingsEntity>(entity =>
        {
            entity.HasIndex(e => new { e.GuildId, e.LogType }).IsUnique();
        });

        modelBuilder.Entity<PlayHistoryEntity>(entity =>
        {
            entity.HasOne(e => e.Requester)
                .WithMany()
                .HasForeignKey(e => e.RequestedBy)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Track)
                .WithMany()
                .HasForeignKey(e => e.TrackId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Guild)
                .WithMany()
                .HasForeignKey(e => e.GuildId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlaylistEntity>(entity =>
        {
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.UserId, e.GuildId, e.Name }).IsUnique();
        });

        modelBuilder.Entity<PlaylistItemEntity>(entity =>
        {
            entity.HasOne(e => e.Playlist)
                .WithMany(p => p.Items)
                .HasForeignKey(e => e.PlaylistId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Track)
                .WithMany()
                .HasForeignKey(e => e.TrackId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<GameStatEntity>(entity =>
        {
            entity.Property(e => e.GuildId);
            entity.Property(e => e.UserId);

            entity.HasIndex(e => new { e.GuildId, e.GameType, e.Elo });

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ReminderEntity>(entity =>
        {
            entity.Property(e => e.CreatorId);
            entity.Property(e => e.TargetUserId);
            entity.Property(e => e.GuildId);
            entity.Property(e => e.ChannelId);

            entity.HasQueryFilter("ActiveOnly", r => r.IsActive);

            entity.HasOne(e => e.Creator)
                .WithMany()
                .HasForeignKey(e => e.CreatorId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.TargetUser)
                .WithMany()
                .HasForeignKey(e => e.TargetUserId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(e => new { e.TriggerTime, e.IsActive });
        });

        modelBuilder.Entity<StarboardConfigEntity>(entity =>
        {
            entity.Property(e => e.GuildId);
            entity.Property(e => e.StarboardChannelId);
            entity.Property(e => e.LogChannelId);
        });

        modelBuilder.Entity<StarredMessageEntity>(entity =>
        {
            entity.Property(e => e.GuildId);
            entity.Property(e => e.OriginalChannelId);
            entity.Property(e => e.OriginalMessageId);
            entity.Property(e => e.AuthorId);
            entity.Property(e => e.StarboardMessageId);

            entity.HasIndex(e => new { e.GuildId, e.OriginalMessageId }).IsUnique();

            entity.HasOne(e => e.Author)
                .WithMany()
                .HasForeignKey(e => e.AuthorId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StarVoteEntity>(entity =>
        {
            entity.Property(e => e.UserId);

            entity.HasOne(e => e.StarredMessage)
                .WithMany(sm => sm.Votes)
                .HasForeignKey(e => e.StarredMessageId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DmRelayChannelEntity>(entity => { entity.Property(e => e.UserId); });
        modelBuilder.Entity<DmRelayMappingEntity>(entity => { entity.HasIndex(e => e.RelayMessageId); });

        modelBuilder.Entity<TunnelEntity>(entity =>
        {
            entity.HasOne(e => e.CreatedByUser)
                .WithMany()
                .HasForeignKey(e => e.CreatedByUserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.Endpoints)
                .WithOne(ep => ep.Tunnel)
                .HasForeignKey(ep => ep.TunnelId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TunnelEndpointEntity>(entity =>
        {
            entity.HasIndex(e => new { e.TunnelId, e.ChannelId }).IsUnique();
            entity.HasIndex(e => e.ChannelId);
            entity.HasIndex(e => e.GuildId);

            entity.HasOne(e => e.Guild)
                .WithMany()
                .HasForeignKey(e => e.GuildId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.AddedByUser)
                .WithMany()
                .HasForeignKey(e => e.AddedByUserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TunnelMessageMappingEntity>(entity =>
        {
            entity.HasIndex(e => new { e.TunnelId, e.MessageId });
            entity.HasIndex(e => new { e.TunnelId, e.OriginMessageId });
            entity.HasIndex(e => e.CreatedAt);

            entity.HasOne(e => e.Tunnel)
                .WithMany()
                .HasForeignKey(e => e.TunnelId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}