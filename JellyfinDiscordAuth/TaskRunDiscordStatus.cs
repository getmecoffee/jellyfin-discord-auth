using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JellyfinDiscordAuth.Services;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace JellyfinDiscordAuth;

/// <summary>Scheduled task that mirrors the currently running Jellyfin task in the Discord bot status.</summary>
public class TaskRunDiscordStatus : IScheduledTask
{
    private readonly ITaskManager _taskManager;
    private readonly DiscordBotService _discordBotService;
    private readonly ILogger<TaskRunDiscordStatus> _logger;

    public TaskRunDiscordStatus(
        ILogger<TaskRunDiscordStatus> logger,
        ITaskManager taskManager,
        DiscordBotService discordBotService)
    {
        _logger = logger;
        _taskManager = taskManager;
        _discordBotService = discordBotService;
        _logger.LogInformation("TaskRunDiscordStatus loaded.");
    }

    /// <inheritdoc />
    public string Name => "Discord Bot Status";

    /// <inheritdoc />
    public string Key => "DiscordBotStatus";

    /// <inheritdoc />
    public string Description => "Updates the Discord bot status with the active running task from the dashboard.";

    /// <inheritdoc />
    public string Category => "Discord";

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.IntervalTrigger,
            DayOfWeek = 0,
            IntervalTicks = 600000000, // 1 minute
        };
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var tasks = _taskManager.ScheduledTasks
            .Where(t => t.State == TaskState.Running && t.CurrentProgress.HasValue)
            .ToList();

        if (_discordBotService.Client == null)
        {
            return;
        }

        if (tasks.Count == 0)
        {
            _logger.LogInformation("No tasks are currently running, clearing Discord bot status.");
            await _discordBotService.Client.SetCustomStatusAsync(null).ConfigureAwait(false);
        }
        else
        {
            var status = string.Join(", ", tasks.Select(t => $"{t.Name} ({t.CurrentProgress:F1}%)"));
            _logger.LogInformation("Updating Discord bot status: {Status}", status);
            await _discordBotService.Client.SetCustomStatusAsync(status).ConfigureAwait(false);
        }
    }
}
