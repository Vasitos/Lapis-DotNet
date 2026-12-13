namespace LapisBot.ServiceConfiguration;

using Configuration;
using Domain.Music;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

public static class ConfigurationCollection
{
    public static void ConfigureDiscordConfiguration(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DiscordConfiguration>(configuration.GetSection("DiscordConfiguration"));
        services.Configure<EmojiConfiguration>(configuration.GetSection("EmojiConfiguration"));
        services.Configure<MusicConfiguration>(configuration.GetSection("MusicConfiguration"));
    }
}