namespace LapisBot.Handlers.Interaction;

using Commands.Music;
using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Reflection;
using Utils;

public class InteractionHandlingService : IHostedService
{
    private readonly DiscordSocketClient _discord;
    private readonly InteractionService _interactions;
    private readonly IServiceProvider _services;
    private readonly IConfiguration _config;
    private readonly ILogger<InteractionService> _logger;

    public InteractionHandlingService(
        DiscordSocketClient discord,
        InteractionService interactions,
        IServiceProvider services,
        IConfiguration config,
        ILogger<InteractionService> logger)
    {
        _discord = discord;
        _interactions = interactions;
        _services = services;
        _config = config;
        _logger = logger;

        _interactions.Log += msg => LogHelper.OnLogAsync(_logger, msg);
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _discord.Ready += OnReadyAsync;
        _discord.JoinedGuild += OnJoinedGuildAsync;
        _discord.InteractionCreated += OnInteractionAsync;
        _interactions.InteractionExecuted += OnInteractionExecutedAsync;

        await _interactions.AddModulesAsync(Assembly.GetEntryAssembly(), _services);

        if (_config.GetValue<bool>("MusicConfiguration:Enabled"))
        {
            await _interactions.AddModuleAsync<MusicCommands>(_services);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _discord.Ready -= OnReadyAsync;
        _discord.JoinedGuild -= OnJoinedGuildAsync;
        _discord.InteractionCreated -= OnInteractionAsync;
        _interactions.InteractionExecuted -= OnInteractionExecutedAsync;
        _interactions.Dispose();
        return Task.CompletedTask;
    }

    private async Task OnReadyAsync()
    {
        try
        {
            await _discord.Rest.DeleteAllGlobalCommandsAsync();
            _logger.LogInformation("Cleared global slash commands to avoid duplicates with guild-scoped commands.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not clear global slash commands.");
        }

        foreach (var guild in _discord.Guilds)
        {
            await RegisterCommandsForGuildAsync(guild);
        }
    }

    private Task OnJoinedGuildAsync(SocketGuild guild)
    {
        return RegisterCommandsForGuildAsync(guild);
    }

    private async Task RegisterCommandsForGuildAsync(SocketGuild guild)
    {
        try
        {
            await _interactions.RegisterCommandsToGuildAsync(guild.Id, deleteMissing: true);
            _logger.LogInformation("Synchronized slash commands for guild '{GuildName}' ({GuildId}).", guild.Name, guild.Id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to synchronize slash commands for guild '{GuildName}' ({GuildId}). Ensure the bot was invited with the 'applications.commands' scope.",
                guild.Name,
                guild.Id);
        }
    }

    private async Task OnInteractionAsync(SocketInteraction interaction)
    {
        try
        {
            var context = new SocketInteractionContext(_discord, interaction);
            await _interactions.ExecuteCommandAsync(context, _services);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception while executing interaction {InteractionId}.", interaction.Id);
            if (interaction.Type == InteractionType.ApplicationCommand)
            {
                await interaction.GetOriginalResponseAsync()
                    .ContinueWith(msg => msg.Result.DeleteAsync());
            }
        }
    }

    private async Task OnInteractionExecutedAsync(ICommandInfo commandInfo, IInteractionContext context, IResult result)
    {
        if (result.IsSuccess)
        {
            return;
        }

        _logger.LogWarning(
            "Interaction command '{Command}' failed ({Error}): {Reason}",
            commandInfo?.Name ?? "unknown",
            result.Error,
            result.ErrorReason);

        var message = string.IsNullOrWhiteSpace(result.ErrorReason)
            ? result.ToString()
            : result.ErrorReason;

        try
        {
            if (context.Interaction.HasResponded)
            {
                await context.Interaction.FollowupAsync(message, ephemeral: true);
            }
            else
            {
                await context.Interaction.RespondAsync(message, ephemeral: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to send interaction error response.");
        }
    }
}