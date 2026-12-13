namespace LapisBot.Infrastructure.ServiceCollection;

using Domain.Canvas.Repositories;
using Domain.Music.Services;
using Infrastructure.HttpRepositories.CanvasRepository;
using LapisBot.Infrastructure.HttpRepositories.AnimeRepository;
using Music;
using Microsoft.Extensions.DependencyInjection;

public static class InfrastructureServiceCollection
{
    public static void AddInfrastructure(this IServiceCollection services)
    {
        services.AddHttpClientsConfiguration();
        services.AddSingleton<IMiscRepository, MiscRepository>();
        services.AddSingleton<IOverlayRepository, OverlayRepository>();
        services.AddSingleton<IWelcomeRepository, WelcomeRepository>();
        services.AddSingleton<IProfileRepository, ProfileRepository>();
        services.AddSingleton<IAnimeRepository, AnimeRepository>();
        services.AddSingleton<IYtDlpService, YtDlpService>();
        services.AddSingleton<IMusicService, MusicService>();
    }
}
