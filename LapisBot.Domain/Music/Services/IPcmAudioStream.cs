namespace LapisBot.Domain.Music.Services;

public interface IPcmAudioStream : IAsyncDisposable
{
    Stream Stream { get; }
}
