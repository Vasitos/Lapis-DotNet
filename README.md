<p align="center"><a target="_blank"><img src="https://user-images.githubusercontent.com/53051438/135736072-706b676f-4eb9-4b74-9a1e-607e14234fc8.png" width="400"></a></p>

# Lapis Bot - Discord Moderation Bot

Lapis Bot is a Discord bot developed to enhance proficiency in Discord.Net and strengthen skills in the .NET framework. With a primary focus on moderation, Lapis Bot aims to provide essential moderation features to Discord servers, ensuring a smooth and well-maintained community environment.

## Features

* Moderation Commands: Lapis Bot includes a set of moderation commands to help server administrators maintain order and address rule violations effectively.

* User Management: Manage user interactions with commands.

* YouTube Music Playback: Stream audio from YouTube and YouTube Music URLs, playlists, or search queries directly in voice channels using `yt-dlp` and `FFmpeg`.

## Getting Started:

### Prerequisites:

- .NET 10.0 or later
- Discord.Net library

### Music Module Requirements:

When running with **Docker**, `ffmpeg`, `yt-dlp`, `deno`, `libopus`, `libsodium`, and `libdave` are installed automatically by `LapisBot/Dockerfile`.

When running **locally on Windows**, make sure the following are installed and available in your `PATH` (or in the application output directory next to `LapisBot.exe`):

- `yt-dlp` (with `deno` 2.3+ recommended for YouTube JS challenge solving)
- `ffmpeg`
- Native Discord voice libraries: `opus.dll`, `libsodium.dll`, and `libdave.dll`

Optional settings can be customized under `MusicConfiguration` in `LapisBot/appsettings.json`:

```json
"MusicConfiguration": {
  "YtDlpPath": "yt-dlp",
  "FfmpegPath": "ffmpeg",
  "MaxPlaylistItems": 50,
  "MaxQueueSize": 200,
  "IdleDisconnectSeconds": 180,
  "CookiesFilePath": ""
}
```

## Usage

Lapis Bot works with slash commands go to your discord server and press `/` to see the different commands.

### Music Commands

- `/play <query>` — Play a YouTube/YouTube Music URL, playlist, or search query.
- `/pause` — Pause the current track.
- `/resume` — Resume playback.
- `/skip` — Skip the current track.
- `/stop` — Stop playback, clear the queue, and disconnect from the voice channel.
- `/queue` — Display the current queue and total duration.
- `/nowplaying` — Show the currently playing track with progress bar.
