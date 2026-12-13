namespace LapisBot.Domain.Music;

public class MusicConfiguration
{
    public bool Enabled { get; set; } = false;
    public string YtDlpPath { get; set; } = "yt-dlp";
    public string FfmpegPath { get; set; } = "ffmpeg";
    public int MaxPlaylistItems { get; set; } = 50;
    public int MaxQueueSize { get; set; } = 200;
    public int IdleDisconnectSeconds { get; set; } = 180;
    public string? CookiesFilePath { get; set; }
}
