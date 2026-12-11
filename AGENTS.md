# AGENTS.md

Guidance for coding agents working in **Assistant.Net**, a Discord bot built on **.NET 11**, **Discord.Net**, **Lavalink4NET**, and **PostgreSQL (EF Core + Npgsql)**.

---

## Project & Runtime Overview

- **Project file:** `src/Assistant.Net/Assistant.Net.csproj`
- **Target framework & language:** `net11.0`
- **Entry point:** `src/Assistant.Net/Startup.cs`
- **Database:** PostgreSQL 19 via EF Core (`AssistantDbContext`)
- **Containers:** `compose.yml` defines `assistant`, `postgres` (`postgres:19-alpine`), `lavalink` (`ghcr.io/lavalink-devs/lavalink:master-alpine`), and `webpo-generator`. `Dockerfile` builds with `--self-contained false -p:PublishSingleFile=false`.

### Common Commands

```bash
# Build
dotnet build src/Assistant.Net/Assistant.Net.csproj

# Run (requires Postgres + appsettings / env vars)
dotnet run --project src/Assistant.Net/Assistant.Net.csproj

# EF Core migrations (design-time)
dotnet ef migrations add <MigrationName> --project src/Assistant.Net/Assistant.Net.csproj

# Full stack via Docker Compose
docker compose up -d --build
```

> Note: There is currently no test project in the repository; verify changes with `dotnet build` and targeted runtime/integration checks where applicable.

---

## Architecture & Directory Map

All source lives under `src/Assistant.Net/`:

- `Startup.cs` — Host construction, `DiscordSocketConfig` (all guild/DM/presence/message content intents enabled, `AlwaysDownloadUsers = true`, `MessageCacheSize = 2000`), `InteractionService` (`UseCompiledLambda = true`), DB migration, and `app.RunAsync()`.
- `Hosting/` — Modular builder/DI extension methods:
  - `HostConfiguration.cs` — Systemd integration, `IMemoryCache`, `appsettings.json` + environment-specific JSON + env vars.
  - `LoggingConfiguration.cs` — Serilog (console + daily rolling file in `logs/log-.txt`).
  - `DatabaseConfiguration.cs` — Pooled `IDbContextFactory<AssistantDbContext>`, `IUnitOfWorkFactory`, `MigrateAssistantDatabaseAsync()`.
  - `HttpClientConfiguration.cs` — Named `HttpClient`s (`GeniusClient`, `UrbanDictionary`, `Reddit`) with loggers removed by default.
  - `LavalinkConfiguration.cs` — Single-node (`AddLavalink`) when `Lavalink:Nodes.Count == 1`, otherwise cluster (`AddLavalinkCluster`).
  - `ServiceRegistration.cs` — Registers all services, Discord event observers, and background workers.
- `Options/` — Strongly typed configuration POCOs with `SectionName` constants (`DiscordOptions`, `DatabaseOptions`, `LavalinkOptions`, `MusicOptions`, `RedditOptions`, `ExternalApiOptions`).
- `Data/`
  - `AssistantDbContext.cs` — Entity configuration, indexes (GIN `pg_trgm`, `jsonb_path_ops`, descending Elo covering index), row versions, complex types, and `"ActiveOnly"` query filter on `ReminderEntity`.
  - `Entities/`, `Enums/` — EF models and enums.
  - `Repositories/Interfaces/` & `Repositories/Impl/` — Repository + `UnitOfWork` / `UnitOfWorkFactory`.
- `Modules/` — Organized by domain (`Admin`, `Games`, `Info`, `Moderation`, `Music`, `Utility`, `Shared`), further split into:
  - `Interaction/` — `InteractionModuleBase<SocketInteractionContext>` (slash, user, message, component, modal handlers).
  - `Prefix/` — `ModuleBase<SocketCommandContext>` (legacy text commands).
  - `Shared/Attributes/` (`RequireBotOwnerAttribute`, `RequireBotOwnerCommandAttribute`) and `Shared/Autocomplete/`.
- `Services/`
  - `Core/` — `DiscordBotService`, `InteractionHandler`, `WebhookService`, `DiscordLoggingExtensions`.
  - `Data/` — `BotSettingsService`, `GameStatsService`, `MessageCleanupQueue`, `MusicHistoryService`, `PlaylistService`, `UserActivityTrackingService`, `UserService`.
  - `Features/` — `DmRelayService`, `LoggingConfigService`, `MessageCleanupWorker`, `PollService`, `ReminderService`, `ReminderWorker`, `StarboardConfigService`, `StarboardService`, and `Tunnel/` (multi-server channel bridging).
  - `Games/` — `GameSessionService`, `GameTimeoutSweeperService`, `Logic/`, `Models/`.
  - `Music/` — `MusicService`, `NowPlayingService`, `Logic/` (`CustomPlayer`, `CustomPlayerOptions`, `MusicModuleHelpers`).
  - `ExternalApis/` — `GeniusLyricsService`, `RedditService`, `UrbanDictionaryService`.
- `Models/` — API DTOs and domain records (`Lyrics`, `Music`, `Reddit`, `UrbanDictionary`).
- `Utilities/` — Helpers, `RegexPatterns`, `AsyncKeyedLock`, `MathUtils` + `SpecialFunctions/`, `Filters/`, and `Ui/` builders.

---

## Key Patterns & Conventions

### 1. C# Features in Use
The codebase actively uses C# modern syntax—keep style consistent and valid under `LangVersion=preview`:
- **`field` keyword** in property setters (`UnitOfWork`, `ReminderEntity`, `TunnelEntity`, `GuildEntity`, `UrbanDictionaryEntry`).
- **`extension(...)` blocks** (`UserExtensions`, `StringExtensions`, `TimeUtils`, `FormatUtils`).
- **`union` declarations** (`GameOpponent` in `GameSessionService`, `ReminderTarget` in `ReminderModule`).
- **`closed record` hierarchies** for discriminated results (`GameCreationResult`, `GameUpdateResult`, `TrackLoadResultInfo`).
- **`System.Threading.Lock`** (`FunCommandsModule`, `TunnelCache`, `PollService`, `ReminderService`, `NowPlayingService`, `WebhookService`, `AsyncKeyedLock`).
- **Collection expressions with `[with(...)]`** (`FunCommandsModule`, `RedditModule`, `PlayModule`, `TicTacToeGame`).
- **Primary constructors** for DI across modules, services, and repositories.

### 2. Lifetime, Database & Concurrency Rules
- **Singleton services + `IUnitOfWorkFactory`:** Services in `ServiceRegistration.cs` are registered as **Singletons** or **Hosted Services**. Never inject `AssistantDbContext` or `IUnitOfWork` into a singleton constructor. Always inject `IUnitOfWorkFactory` (or `IDbContextFactory<AssistantDbContext>`) and create a short-lived scope per operation:
  ```csharp
  await using var uow = await uowFactory.CreateAsync().ConfigureAwait(false);
  ```
- **Raw SQL / JSONB upserts:** `GuildRepository`, `UserRepository`, and `DmRelayRepository` use `ExecuteSqlAsync` with PostgreSQL `INSERT ... ON CONFLICT DO UPDATE` and `jsonb_set` to avoid race conditions on concurrent updates. `TunnelRepository` queries JSONB endpoints with `EF.Functions.JsonContains` against the GIN index.
- **EF query filters:** `ReminderEntity` has a named query filter `"ActiveOnly"` (`x => x.Schedule.IsActive`). Use `.IgnoreQueryFilters(["ActiveOnly"])` when querying paused or arbitrary reminders (see `ReminderRepository`).
- **Async locking:** Use `AsyncKeyedLock<TKey>` (`Utilities/AsyncKeyedLock.cs`) for per-guild, per-user, or per-game async critical sections.
  - When acquiring multiple locks simultaneously (e.g., two user IDs in `PlaylistService.SharePlaylistAsync` or multiple message IDs in `StarboardService.ProcessMessagesBulkDeletedAsync`), **always sort keys** to prevent deadlocks.
- **Per-tunnel ordering:** `TunnelService` serializes work per tunnel via `TunnelWorkQueue` (unbounded `Channel<Func<Task>>`).
- **Webhook leases:** `WebhookService.GetOrCreateWebhookClientAsync` returns a reference-counted `WebhookClientLease`. Always dispose it with `using var webhookLease = ...` so retired/evicted `DiscordWebhookClient` instances are properly disposed.

### 3. Discord.Net Interaction & Gateway Conventions
- **Do not block the gateway thread:** Gateway event handlers (`UserActivityTrackingService`, `UserLogger`, `MessageLogger`, `VoiceLogger`, `PresenceLogger`, `StarboardService`, `DmRelayService`, `InteractionHandler`) offload async work via `Task.Run(...)` or enqueue onto channels (`TunnelService`). Always handle/log exceptions inside background `Task.Run` blocks.
- **Components V2:** Rich UI responses use `ComponentBuilderV2`, `ContainerBuilder`, `SectionBuilder`, `TextDisplayBuilder`, `ThumbnailBuilder`, and `MediaGalleryBuilder`.
  - Always pass `flags: MessageFlags.ComponentsV2` when sending or modifying messages with Components V2.
  - When modifying an existing text/defer message to Components V2, clear `props.Content = ""` (or `null`) and set `props.Flags = MessageFlags.ComponentsV2`.
- **Custom IDs & ownership:** Component/modal custom IDs use colon-delimited schemes matching `[ComponentInteraction("prefix:*:*", true)]` / `[ModalInteraction(..., true)]`. Keep IDs under Discord's 100-character limit and verify `requesterId` where interactive UIs belong to the invoking user.
- **Mentions & cleanup:** Prefix commands and webhook/log messages typically pass `allowedMentions: AllowedMentions.None` to prevent unintended pings. Scheduled auto-deletions go through `MessageCleanupQueue.ScheduleAsync(...)` (backed by PostgreSQL `PendingMessageDeletions` and `MessageCleanupWorker`).
- **Attachments:** Download attachments via `AttachmentUtils` and always release them in a `finally` block using `AttachmentUtils.DisposeFileAttachments(...)`.
- **`ConfigureAwait(false)`:** Consistently used on awaited calls throughout services, modules, and repositories.

### 4. Music & Lavalink Conventions
- Music modules inherit from `MusicInteractionModuleBase` or `MusicPrefixModuleBase` and retrieve players via `GetVerifiedPlayerAsync(...)` / `RunPlayerCommandAsync(...)`.
- Custom player logic lives in `CustomPlayer` (`Services/Music/Logic/CustomPlayer.cs`), which handles voice channel status updates (debounced via `StatusDebounceInterval`), inactivity disconnection (`IInactivityPlayerListener`), and delayed play-history recording (`HistoryRecordThreshold` = 10s).
- Custom Lavalink plugin filters (like `WobbleFilterOptions`) implement `IFilterOptions` and populate `filterMap.AdditionalFilters["pluginFilters"]`.

---

## Adding New Features Checklist

1. **New Option section:** Add a class in `Options/` with `public const string SectionName = "...";`, bind it in `Hosting/` (and document env overrides in `compose.yml` if applicable).
2. **New Database Entity / Column:** Add entity/enum under `Data/`, register `DbSet<>` and fluent configuration in `AssistantDbContext.OnModelCreating`, expose methods through a repository interface + implementation + `IUnitOfWork`, and generate an EF Core migration.
3. **New Service / Observer / Worker:** Register in `Hosting/ServiceRegistration.cs`. Use `IUnitOfWorkFactory` for DB access, `IMemoryCache` + `AsyncKeyedLock` for cached guild/bot settings, and `IHostedService`/`BackgroundService` for event hooks or periodic loops.
4. **New Commands:** Place slash/component/modal commands in `Modules/<Domain>/Interaction/` and prefix commands in `Modules/<Domain>/Prefix/`. Modules are auto-discovered by `Assembly.GetEntryAssembly()` in `InteractionHandler.cs`. Enforce guild context (`[CommandContextType(InteractionContextType.Guild)]` + `[RequireContext(ContextType.Guild)]`) and permissions (`[RequireBotOwner]`, `[RequireUserPermission]`, `[DefaultMemberPermissions]`) as appropriate.
