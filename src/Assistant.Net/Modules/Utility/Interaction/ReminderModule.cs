using Assistant.Net.Services.Features;
using Assistant.Net.Utilities;
using Assistant.Net.Utilities.Ui;
using Discord;
using Discord.Interactions;

namespace Assistant.Net.Modules.Utility.Interaction;

public union ReminderTarget(IUser, ITextChannel);

public class ReminderModule(ReminderService reminderService)
    : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("remind", "Set a reminder for yourself, another user, or a channel.")]
    [CommandContextType(InteractionContextType.Guild)]
    [RequireContext(ContextType.Guild)]
    public async Task RemindAsync(
        [Summary("target", "Who or what to remind (User or Channel). Leave empty for yourself.")]
        IMentionable? target = null)
    {
        ReminderTarget reminderTarget;
        switch (target)
        {
            case null:
                reminderTarget = Context.User;
                break;
            case IUser { IsBot: true }:
                await RespondAsync("You cannot set reminders for bots.", ephemeral: true).ConfigureAwait(false);
                return;
            case IUser user when user.Id != Context.User.Id &&
                                 (Context.User as IGuildUser)?.GuildPermissions is not { ManageMessages: true }:
                await RespondAsync("You need 'Manage Messages' permission to set reminders for other users.",
                    ephemeral: true).ConfigureAwait(false);
                return;
            case IUser user:
                reminderTarget = user;
                break;
            case ITextChannel channel:
                reminderTarget = channel;
                break;
            default:
                await RespondAsync("Invalid target. Please select a User or a Text Channel.", ephemeral: true)
                    .ConfigureAwait(false);
                return;
        }

        var (targetId, isDm, contextLabel) = reminderTarget switch
        {
            IUser user when user.Id == Context.User.Id => (user.Id, true, "Yourself"),
            IUser user => (user.Id, true, $"@{user.Username}"),
            ITextChannel channel => (channel.Id, false, $"#{channel.Name}")
        };

        var typeStr = isDm ? "dm" : "channel";
        var customId = $"remind:create:modal:{targetId}:{typeStr}";

        var modal = new ReminderCreateModal { Title = $"Set Reminder: {contextLabel}" };
        await RespondWithModalAsync(customId, modal).ConfigureAwait(false);
    }

    [ModalInteraction("remind:create:modal:*:*", true)]
    [RequireContext(ContextType.Guild)]
    public async Task HandleCreateModalAsync(string targetIdStr, string typeStr, ReminderCreateModal modal)
    {
        await DeferAsync().ConfigureAwait(false);

        if (!ulong.TryParse(targetIdStr, out var targetId))
        {
            await FollowupAsync("Invalid target ID.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        var isDm = typeStr == "dm";
        var channelId = Context.Channel.Id;
        var targetUserId = isDm ? targetId : Context.User.Id;

        if (!isDm) channelId = targetId;

        await CreateReminderLogicAsync(
            modal.Time,
            modal.Message,
            isDm,
            targetUserId,
            channelId,
            modal.Repeat,
            modal.ReminderTitle
        ).ConfigureAwait(false);
    }

    private async Task CreateReminderLogicAsync(
        string timeString,
        string message,
        bool isDm,
        ulong targetUserId,
        ulong channelId,
        string? recurrence = null,
        string? title = null)
    {
        var parsedTime = ReminderService.ParseTime(timeString);

        if (parsedTime == null)
        {
            await FollowupAsync(
                "Invalid time format. Please use a recognizable format (e.g., 'in 5 minutes', 'at 2:30 PM', 'tomorrow 9am').",
                ephemeral: true).ConfigureAwait(false);
            return;
        }

        if (parsedTime.Value <= DateTime.UtcNow)
        {
            await FollowupAsync("Reminder time must be in the future.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        if (!string.IsNullOrWhiteSpace(recurrence) && !IsValidRecurrence(recurrence))
        {
            await FollowupAsync(
                "Invalid recurrence interval. Use 'daily', 'weekly', 'monthly', 'yearly', 'hourly', 'minutely', 'every X unit', or 'none'.",
                ephemeral: true).ConfigureAwait(false);
            return;
        }

        var dTargetId = targetUserId == Context.User.Id && isDm ? null : (ulong?)targetUserId;

        var reminder = await reminderService.CreateReminderAsync(
            Context.User.Id,
            Context.Guild.Id,
            channelId,
            message,
            parsedTime.Value,
            isDm,
            dTargetId,
            recurrence,
            title).ConfigureAwait(false);

        if (reminder != null)
        {
            var targetDisplay = isDm
                ? targetUserId == Context.User.Id ? "you" : $"<@{targetUserId}>"
                : $"<#{channelId}>";

            var container = new ContainerBuilder()
                .WithTextDisplay(new TextDisplayBuilder("# ✅ Reminder Set!"))
                .WithTextDisplay(new TextDisplayBuilder(
                    $"I will remind {targetDisplay} {reminder.Schedule.TriggerTime.GetRelativeTime()}."))
                .WithSeparator()
                .WithTextDisplay(new TextDisplayBuilder($"**Message:** \"{reminder.Message.Truncate(500)}\""))
                .WithTextDisplay(new TextDisplayBuilder($"**ID:** `{reminder.Id}`"))
                .WithTextDisplay(
                    new TextDisplayBuilder($"**Time:** {reminder.Schedule.TriggerTime.GetLongDateTime()}"));

            if (!string.IsNullOrWhiteSpace(reminder.Title))
                container.WithTextDisplay(new TextDisplayBuilder($"**Title:** {reminder.Title}"));

            if (reminder.Schedule.Recurrence != null)
                container.WithTextDisplay(new TextDisplayBuilder($"**Repeats:** {reminder.Schedule.Recurrence}"));

            var components = new ComponentBuilderV2().WithContainer(container).Build();

            await FollowupAsync(components: components, flags: MessageFlags.ComponentsV2,
                allowedMentions: AllowedMentions.None).ConfigureAwait(false);
        }
        else
        {
            await FollowupAsync("Failed to create the reminder due to an internal error.", ephemeral: true)
                .ConfigureAwait(false);
        }
    }

    [SlashCommand("reminders", "Manage your reminders.")]
    public async Task ListRemindersAsync()
    {
        await DeferAsync(true).ConfigureAwait(false);
        var reminders = await reminderService.ListUserRemindersAsync(Context.User.Id).ConfigureAwait(false);

        var components = ReminderUiBuilder.BuildReminderList(reminders, Context.User, 1);
        await FollowupAsync(components: components, ephemeral: true, flags: MessageFlags.ComponentsV2)
            .ConfigureAwait(false);
    }

    [ComponentInteraction(ReminderUiBuilder.IdPage + ":*", true)]
    public async Task HandlePaginationAsync(int page)
    {
        await DeferAsync().ConfigureAwait(false);
        var reminders = await reminderService.ListUserRemindersAsync(Context.User.Id).ConfigureAwait(false);
        var components = ReminderUiBuilder.BuildReminderList(reminders, Context.User, page);

        await ModifyOriginalResponseAsync(msg =>
        {
            msg.Components = components;
            msg.Flags = MessageFlags.ComponentsV2;
        }).ConfigureAwait(false);
    }

    [ComponentInteraction(ReminderUiBuilder.IdList + ":*", true)]
    public async Task HandleBackToListAsync(int page)
    {
        await HandlePaginationAsync(page);
    }

    [ComponentInteraction(ReminderUiBuilder.IdManage + ":*", true)]
    public async Task HandleManageAsync(int reminderId)
    {
        await DeferAsync(true).ConfigureAwait(false);
        var reminder = await reminderService.GetReminderAsync(Context.User.Id, reminderId).ConfigureAwait(false);

        if (reminder == null)
        {
            await FollowupAsync("Reminder not found or you don't have permission to manage it.", ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        var components = ReminderUiBuilder.BuildManageReminder(reminder);
        await ModifyOriginalResponseAsync(msg =>
        {
            msg.Components = components;
            msg.Flags = MessageFlags.ComponentsV2;
        }).ConfigureAwait(false);
    }

    [ComponentInteraction(ReminderUiBuilder.IdDelete + ":*", true)]
    public async Task HandleDeleteAsync(int reminderId)
    {
        await DeferAsync(true).ConfigureAwait(false);
        var (success, found) =
            await reminderService.DeleteReminderAsync(Context.User.Id, reminderId).ConfigureAwait(false);

        if (!found || !success)
        {
            await FollowupAsync("Failed to delete the reminder. It may no longer exist.", ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        var reminders = await reminderService.ListUserRemindersAsync(Context.User.Id).ConfigureAwait(false);
        var components = ReminderUiBuilder.BuildReminderList(reminders, Context.User, 1);

        await ModifyOriginalResponseAsync(msg =>
        {
            msg.Components = components;
            msg.Flags = MessageFlags.ComponentsV2;
        }).ConfigureAwait(false);
    }

    [ComponentInteraction(ReminderUiBuilder.IdToggle + ":*", true)]
    public async Task HandleToggleAsync(int reminderId)
    {
        await DeferAsync(true).ConfigureAwait(false);
        var reminder = await reminderService.GetReminderAsync(Context.User.Id, reminderId).ConfigureAwait(false);

        if (reminder == null)
        {
            await FollowupAsync("Reminder not found.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        var (success, _, updatedReminder) = await reminderService.EditReminderAsync(
            Context.User.Id, reminderId, isActive: !reminder.Schedule.IsActive).ConfigureAwait(false);

        if (!success || updatedReminder == null)
        {
            await FollowupAsync("Failed to update reminder status.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        var components = ReminderUiBuilder.BuildManageReminder(updatedReminder);
        await ModifyOriginalResponseAsync(msg =>
        {
            msg.Components = components;
            msg.Flags = MessageFlags.ComponentsV2;
        }).ConfigureAwait(false);
    }

    [ComponentInteraction(ReminderUiBuilder.IdListToggle + ":*:*", true)]
    public async Task HandleListToggleAsync(int page, int reminderId)
    {
        await DeferAsync().ConfigureAwait(false);
        var reminder = await reminderService.GetReminderAsync(Context.User.Id, reminderId).ConfigureAwait(false);

        if (reminder == null)
        {
            await FollowupAsync("Reminder not found.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        var (success, _, _) = await reminderService.EditReminderAsync(
            Context.User.Id, reminderId, isActive: !reminder.Schedule.IsActive).ConfigureAwait(false);

        if (!success)
        {
            await FollowupAsync("Failed to update reminder status.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        var reminders = await reminderService.ListUserRemindersAsync(Context.User.Id).ConfigureAwait(false);
        var components = ReminderUiBuilder.BuildReminderList(reminders, Context.User, page);
        await ModifyOriginalResponseAsync(msg =>
        {
            msg.Components = components;
            msg.Flags = MessageFlags.ComponentsV2;
        }).ConfigureAwait(false);
    }

    [ComponentInteraction(ReminderUiBuilder.IdListDelete + ":*:*", true)]
    public async Task HandleListDeleteAsync(int page, int reminderId)
    {
        await DeferAsync().ConfigureAwait(false);
        var (success, found) =
            await reminderService.DeleteReminderAsync(Context.User.Id, reminderId).ConfigureAwait(false);

        if (!found || !success)
        {
            await FollowupAsync("Failed to delete the reminder. It may no longer exist.", ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        var reminders = await reminderService.ListUserRemindersAsync(Context.User.Id).ConfigureAwait(false);
        var components = ReminderUiBuilder.BuildReminderList(reminders, Context.User, page);

        await ModifyOriginalResponseAsync(msg =>
        {
            msg.Components = components;
            msg.Flags = MessageFlags.ComponentsV2;
        }).ConfigureAwait(false);
    }

    [ComponentInteraction(ReminderUiBuilder.IdEditModal + ":*", true)]
    public async Task HandleEditModalPromptAsync(int reminderId)
    {
        var reminder = await reminderService.GetReminderAsync(Context.User.Id, reminderId).ConfigureAwait(false);
        if (reminder == null)
        {
            await RespondAsync("Reminder not found.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        var rec = reminder.Schedule.Recurrence ?? "none";
        var radioOptions = new List<RadioGroupOptionProperties>
        {
            new() { Label = "None", Value = "none", IsDefault = rec == "none" },
            new() { Label = "Hourly", Value = "hourly", IsDefault = rec == "hourly" },
            new() { Label = "Daily", Value = "daily", IsDefault = rec == "daily" },
            new() { Label = "Weekly", Value = "weekly", IsDefault = rec == "weekly" },
            new() { Label = "Monthly", Value = "monthly", IsDefault = rec == "monthly" }
        };

        string[] stds = ["none", "hourly", "daily", "weekly", "monthly", "yearly"];
        radioOptions.Add(!stds.Contains(rec)
            ? new RadioGroupOptionProperties { Label = $"Custom ({rec})", Value = rec, IsDefault = true }
            : new RadioGroupOptionProperties { Label = "Yearly", Value = "yearly", IsDefault = rec == "yearly" });

        var modalBuilder = new ModalBuilder()
            .WithTitle($"Edit Reminder #{reminder.Id}")
            .AddTextInput("Title (Optional)", "reminder_title", value: reminder.Title, required: false, maxLength: 200)
            .AddTextInput("Message", "message", TextInputStyle.Paragraph, value: reminder.Message, maxLength: 1000)
            .AddTextInput("Time (e.g., 'in 1 hour', 'tomorrow')", "time", placeholder: "Leave empty to keep current",
                required: false)
            .AddRadioGroup("Repeat", "repeat", radioOptions, false);

        if (reminder.IsDm)
        {
            var currentTargetId = reminder.TargetUserId ?? reminder.CreatorId;
            var menu = new SelectMenuBuilder()
                .WithCustomId("remind:edit:user")
                .WithType(ComponentType.UserSelect)
                .WithMinValues(1)
                .WithMaxValues(1);
            menu.AddDefaultValue(currentTargetId, SelectDefaultValueType.User);
            modalBuilder.AddSelectMenu("Target User", menu);
            await RespondWithModalAsync(modalBuilder.WithCustomId($"remind:modal:edit:user:{reminder.Id}").Build())
                .ConfigureAwait(false);
        }
        else
        {
            var menu = new SelectMenuBuilder()
                .WithCustomId("remind:edit:chan")
                .WithType(ComponentType.ChannelSelect)
                .WithChannelTypes(ChannelType.Text)
                .WithMinValues(1)
                .WithMaxValues(1);
            if (reminder.ChannelId != 0)
                menu.AddDefaultValue(reminder.ChannelId, SelectDefaultValueType.Channel);
            modalBuilder.AddSelectMenu("Target Channel", menu);
            await RespondWithModalAsync(modalBuilder.WithCustomId($"remind:modal:edit:channel:{reminder.Id}").Build())
                .ConfigureAwait(false);
        }
    }

    [ModalInteraction("remind:modal:edit:user:*", true)]
    public Task HandleEditUserModalSubmitAsync(int reminderId, ReminderEditUserModal modal) =>
        HandleEditModalSubmitAsync(reminderId, modal, modal.TargetUser, null);

    [ModalInteraction("remind:modal:edit:channel:*", true)]
    public Task HandleEditChannelModalSubmitAsync(int reminderId, ReminderEditChannelModal modal) =>
        HandleEditModalSubmitAsync(reminderId, modal, null, modal.TargetChannel);

    private async Task HandleEditModalSubmitAsync(int reminderId, ReminderEditModal modal, IUser[]? selectedUsers,
        IChannel[]? selectedChannels)
    {
        await DeferAsync(true).ConfigureAwait(false);

        DateTime? newParsedTime = null;
        if (!string.IsNullOrWhiteSpace(modal.Time))
        {
            newParsedTime = ReminderService.ParseTime(modal.Time);
            if (newParsedTime == null)
            {
                await FollowupAsync("Invalid time format provided.", ephemeral: true)
                    .ConfigureAwait(false);
                return;
            }

            if (newParsedTime <= DateTime.UtcNow)
            {
                await FollowupAsync("New reminder time must be in the future.", ephemeral: true)
                    .ConfigureAwait(false);
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(modal.Repeat) && !IsValidRecurrence(modal.Repeat))
        {
            await FollowupAsync("Invalid recurrence interval provided.", ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        ulong? newChannelId = null;
        ulong? newTargetUserId = null;

        if (selectedUsers is { Length: > 0 })
        {
            var user = selectedUsers[0];
            if (user.IsBot)
            {
                await FollowupAsync("You cannot set a reminder for a bot.", ephemeral: true).ConfigureAwait(false);
                return;
            }

            newTargetUserId = user.Id;
        }
        else if (selectedChannels is { Length: > 0 })
        {
            newChannelId = selectedChannels[0].Id;
        }

        var (success, found, updatedReminder) = await reminderService.EditReminderAsync(
            Context.User.Id,
            reminderId,
            modal.Message,
            newParsedTime,
            modal.Repeat,
            modal.ReminderTitle,
            newChannelId,
            newTargetUserId
        ).ConfigureAwait(false);

        if (!found)
        {
            await FollowupAsync("Reminder not found.", ephemeral: true).ConfigureAwait(false);
            return;
        }

        if (!success || updatedReminder == null)
        {
            await FollowupAsync("Failed to apply edits due to an internal error.", ephemeral: true)
                .ConfigureAwait(false);
            return;
        }

        var components = ReminderUiBuilder.BuildManageReminder(updatedReminder);
        await ModifyOriginalResponseAsync(msg =>
        {
            msg.Components = components;
            msg.Flags = MessageFlags.ComponentsV2;
        }).ConfigureAwait(false);
    }

    private static bool IsValidRecurrence(string recurrence)
    {
        recurrence = recurrence.ToLowerInvariant();
        if (recurrence == "none") return true;
        string[] validUnits = ["daily", "weekly", "monthly", "yearly", "hourly", "minutely"];
        if (validUnits.Contains(recurrence)) return true;
        if (!recurrence.StartsWith("every")) return false;
        var parts = recurrence.Split([' '], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || !int.TryParse(parts[1], out var count) || count <= 0) return false;
        string[] validEveryUnits =
        [
            "day", "days", "week", "weeks", "month", "months", "year", "years", "hour", "hours", "minute",
            "minutes"
        ];
        return validEveryUnits.Contains(parts[2]);
    }
}

public class ReminderCreateModal : IModal
{
    [InputLabel("Title (Optional)")]
    [RequiredInput(false)]
    [ModalTextInput("reminder_title", placeholder: "e.g., Weekly Meeting", maxLength: 200)]
    public string? ReminderTitle { get; set; }

    [InputLabel("Message")]
    [ModalTextInput("message", TextInputStyle.Paragraph, "What do you need to be reminded about?",
        maxLength: 1000)]
    public string Message { get; set; } = string.Empty;

    [InputLabel("When?")]
    [ModalTextInput("time", placeholder: "e.g., in 5 mins, tomorrow 9am")]
    public string Time { get; set; } = string.Empty;

    [InputLabel("Repeat")]
    [RequiredInput(false)]
    [ModalRadioGroup("repeat")]
    [ModalRadioGroupOption("None", "none", isDefault: true)]
    [ModalRadioGroupOption("Hourly", "hourly")]
    [ModalRadioGroupOption("Daily", "daily")]
    [ModalRadioGroupOption("Weekly", "weekly")]
    [ModalRadioGroupOption("Monthly", "monthly")]
    public string? Repeat { get; set; }

    public string Title { get; set; } = "Set Reminder";
}

public abstract class ReminderEditModal : IModal
{
    [ModalTextInput("reminder_title")] public string? ReminderTitle { get; set; }
    [ModalTextInput("message")] public string Message { get; set; } = string.Empty;
    [ModalTextInput("time")] public string? Time { get; set; }
    [ModalRadioGroup("repeat")] public string? Repeat { get; set; }
    public string Title { get; set; } = "Edit Reminder";
}

public class ReminderEditUserModal : ReminderEditModal
{
    [ModalUserSelect("remind:edit:user")] public IUser[]? TargetUser { get; set; }
}

public class ReminderEditChannelModal : ReminderEditModal
{
    [ModalChannelSelect("remind:edit:chan")]
    public IChannel[]? TargetChannel { get; set; }
}