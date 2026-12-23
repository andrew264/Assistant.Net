using Assistant.Net.Data.Entities;
using Discord;

namespace Assistant.Net.Utilities.Ui;

public static class ReminderUiBuilder
{
    private const int ItemsPerPage = 4;
    private const int MaxListMessageLength = 600;

    public const string IdManage = "remind:manage";
    public const string IdPage = "remind:page";
    public const string IdList = "remind:list";
    public const string IdEditModal = "remind:edit_modal";
    public const string IdToggle = "remind:toggle";
    public const string IdDelete = "remind:delete";
    public const string IdListToggle = "remind:list_toggle";
    public const string IdListDelete = "remind:list_delete";

    public static MessageComponent BuildReminderList(List<ReminderEntity> reminders, IUser user, int currentPage)
    {
        var totalReminders = reminders.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling((double)totalReminders / ItemsPerPage));
        currentPage = Math.Clamp(currentPage, 1, totalPages);

        var container = new ContainerBuilder()
            .WithSection(s => s
                .AddComponent(new TextDisplayBuilder("# Your Reminders"))
                .AddComponent(new TextDisplayBuilder($"Found {totalReminders} reminder(s)."))
                .WithAccessory(new ThumbnailBuilder
                {
                    Media = new UnfurledMediaItemProperties
                        { Url = user.GetDisplayAvatarUrl() ?? user.GetDefaultAvatarUrl() },
                    Size = ThumbnailSize.Small
                })
            )
            .WithSeparator();

        if (totalReminders == 0)
        {
            container.WithTextDisplay(new TextDisplayBuilder("You don't have any reminders set."));
            return new ComponentBuilderV2().WithContainer(container).Build();
        }

        var items = reminders.Skip((currentPage - 1) * ItemsPerPage).Take(ItemsPerPage).ToList();
        var now = DateTime.UtcNow;

        container.WithCollapsible(collapsible =>
        {
            foreach (var r in items)
            {
                var labelTitle = string.IsNullOrWhiteSpace(r.Title)
                    ? $"Reminder #{r.Id}"
                    : $"{r.Title} (#{r.Id})";
                var status = r.Schedule.IsActive ? "Active" : "Paused";
                var label = $"{labelTitle} | {status}".Truncate(100);

                var plainTime = FormatPlainRelativeTime(r.Schedule.TriggerTime, now);
                var singleLineMessage = r.Message.ReplaceLineEndings(" ").Trim();
                var description = $"{plainTime} • {singleLineMessage}".Truncate(100);

                var target = r.IsDm
                    ? r.TargetUserId == r.CreatorId ? "DM to Self" : $"DM to <@{r.TargetUserId}>"
                    : $"Channel <#{r.ChannelId}>";
                var repeats = r.Schedule.Recurrence ?? "None";
                var nextTrigger = r.Schedule.TriggerTime > now
                    ? $"{r.Schedule.TriggerTime.GetLongDateTime()} ({r.Schedule.TriggerTime.GetRelativeTime()})"
                    : $"{r.Schedule.TriggerTime.GetLongDateTime()} (Overdue/Pending)";

                var messagePreview = r.Message.Truncate(MaxListMessageLength);
                var details =
                    $"> {messagePreview}\n**Next:** {nextTrigger}\n**Target:** {target} | **Repeats:** {repeats}";

                var toggleLabel = r.Schedule.IsActive ? "Pause" : "Resume";
                var toggleEmoji = new Emoji(r.Schedule.IsActive ? "⏸️" : "▶️");

                collapsible.AddItem(
                    label,
                    [
                        new TextDisplayBuilder(details),
                        new ActionRowBuilder()
                            .WithOverflowMenu(menu => menu
                                .WithGroup(group => group
                                    .WithLabel("Quick Actions")
                                    .WithMenuActionItem("View Details", $"{IdManage}:{r.Id}",
                                        emote: new Emoji("🔍"))
                                    .WithMenuActionItem("Edit Details", $"{IdEditModal}:{r.Id}",
                                        emote: new Emoji("📝"))
                                    .WithMenuActionItem(toggleLabel, $"{IdListToggle}:{currentPage}:{r.Id}",
                                        emote: toggleEmoji))
                                .WithGroup(group => group
                                    .WithLabel("Danger Zone")
                                    .WithMenuActionItem("Delete", $"{IdListDelete}:{currentPage}:{r.Id}",
                                        MenuActionItemStyle.Danger, emote: new Emoji("🗑️"))))
                    ],
                    description,
                    false);
            }
        });

        container.WithTextDisplay(new TextDisplayBuilder($"Page {currentPage} of {totalPages}"));

        if (totalPages > 1)
            container.WithActionRow(new ActionRowBuilder()
                .WithButton("◀ Prev", $"{IdPage}:{currentPage - 1}", ButtonStyle.Secondary,
                    disabled: currentPage <= 1)
                .WithButton("Next ▶", $"{IdPage}:{currentPage + 1}", ButtonStyle.Secondary,
                    disabled: currentPage >= totalPages)
            );

        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    public static MessageComponent BuildManageReminder(ReminderEntity reminder)
    {
        var container = new ContainerBuilder();
        var statusText = reminder.Schedule.IsActive ? "Active" : "Paused";

        container.WithTextDisplay(new TextDisplayBuilder($"# Manage Reminder `{reminder.Id}`"));
        container.WithTextDisplay(new TextDisplayBuilder($"**Status:** {statusText}"));
        container.WithSeparator();

        var title = string.IsNullOrWhiteSpace(reminder.Title) ? "*(No Title)*" : reminder.Title;
        var target = reminder.IsDm
            ? reminder.TargetUserId == reminder.CreatorId ? "DM to Self" : $"DM to <@{reminder.TargetUserId}>"
            : $"Channel <#{reminder.ChannelId}>";

        var repeats = reminder.Schedule.Recurrence ?? "None";
        var nextTrigger = reminder.Schedule.TriggerTime > DateTime.UtcNow
            ? $"{reminder.Schedule.TriggerTime.GetLongDateTime()} ({reminder.Schedule.TriggerTime.GetRelativeTime()})"
            : $"{reminder.Schedule.TriggerTime.GetLongDateTime()} (Overdue/Pending)";

        container.WithTextDisplay(new TextDisplayBuilder($"**Title:** {title}"));
        container.WithTextDisplay(new TextDisplayBuilder($"**Message:**\n> {reminder.Message}"));
        container.WithTextDisplay(new TextDisplayBuilder($"**Next Trigger:** {nextTrigger}"));
        container.WithTextDisplay(new TextDisplayBuilder($"**Repeats:** {repeats}"));
        container.WithTextDisplay(new TextDisplayBuilder($"**Target:** {target}"));
        container.WithSeparator();

        var toggleLabel = reminder.Schedule.IsActive ? "Pause" : "Resume";
        var toggleStyle = reminder.Schedule.IsActive ? ButtonStyle.Secondary : ButtonStyle.Success;

        container.WithActionRow(new ActionRowBuilder()
            .WithButton("Edit Details", $"{IdEditModal}:{reminder.Id}", ButtonStyle.Primary, new Emoji("📝"))
            .WithButton(toggleLabel, $"{IdToggle}:{reminder.Id}", toggleStyle,
                new Emoji(reminder.Schedule.IsActive ? "⏸️" : "▶️"))
            .WithButton("Delete", $"{IdDelete}:{reminder.Id}", ButtonStyle.Danger, new Emoji("🗑️"))
        );

        container.WithActionRow(new ActionRowBuilder()
            .WithButton("Back to List", $"{IdList}:1", ButtonStyle.Secondary, new Emoji("◀️"))
        );

        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    private static string FormatPlainRelativeTime(DateTime triggerTimeUtc, DateTime nowUtc)
    {
        var remaining = triggerTimeUtc - nowUtc;
        if (remaining <= TimeSpan.Zero) return "Past due";
        if (remaining.TotalDays >= 1) return $"In {(int)remaining.TotalDays}d {remaining.Hours}h";
        if (remaining.TotalHours >= 1) return $"In {(int)remaining.TotalHours}h {remaining.Minutes}m";
        if (remaining.TotalMinutes >= 1) return $"In {(int)remaining.TotalMinutes}m";
        return $"In {Math.Max(1, (int)remaining.TotalSeconds)}s";
    }
}