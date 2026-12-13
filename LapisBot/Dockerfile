#See https://aka.ms/customizecontainer to learn how to customize your debug container and how Visual Studio uses this Dockerfile to build your images for faster debugging.

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS base
USER root
RUN apt-get update && apt-get install -y --no-install-recommends \
    ffmpeg \
    libopus0 \
    libopus-dev \
    libsodium23 \
    libsodium-dev \
    ca-certificates \
    curl \
    unzip \
    && rm -rf /var/lib/apt/lists/* \
    && OPUS_SO="$(find /usr/lib -name 'libopus.so*' -type f | head -n 1)" \
    && SODIUM_SO="$(find /usr/lib -name 'libsodium.so*' -type f | head -n 1)" \
    && ln -sf "$OPUS_SO" /usr/local/lib/libopus.so \
    && ln -sf "$OPUS_SO" /usr/local/lib/opus.so \
    && ln -sf "$SODIUM_SO" /usr/local/lib/libsodium.so \
    && ARCH="$(dpkg --print-architecture)" \
    && if [ "$ARCH" = "arm64" ]; then \
         YTDLP_BIN="yt-dlp_linux_aarch64"; \
         DENO_ZIP="deno-aarch64-unknown-linux-gnu.zip"; \
         DAVE_ZIP="libdave-Linux-ARM64-boringssl.zip"; \
       else \
         YTDLP_BIN="yt-dlp_linux"; \
         DENO_ZIP="deno-x86_64-unknown-linux-gnu.zip"; \
         DAVE_ZIP="libdave-Linux-X64-boringssl.zip"; \
       fi \
    && curl -fsSL "https://github.com/yt-dlp/yt-dlp/releases/latest/download/${YTDLP_BIN}" -o /usr/local/bin/yt-dlp \
    && chmod a+rx /usr/local/bin/yt-dlp \
    && curl -fsSL "https://github.com/denoland/deno/releases/latest/download/${DENO_ZIP}" -o /tmp/deno.zip \
    && unzip -q -o /tmp/deno.zip -d /usr/local/bin deno \
    && chmod a+rx /usr/local/bin/deno \
    && rm -f /tmp/deno.zip \
    && DAVE_URL="$(curl -fsSL https://api.github.com/repos/discord/libdave/releases/latest | grep -oE "https://[^\"]+${DAVE_ZIP}" | head -n 1)" \
    && curl -fsSL "$DAVE_URL" -o /tmp/libdave.zip \
    && mkdir -p /tmp/libdave \
    && unzip -q -o /tmp/libdave.zip -d /tmp/libdave \
    && DAVE_SO="$(find /tmp/libdave -name 'libdave.so' -type f | head -n 1)" \
    && cp "$DAVE_SO" /usr/local/lib/libdave.so \
    && rm -rf /tmp/libdave /tmp/libdave.zip \
    && ldconfig
USER app
WORKDIR /app

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["LapisBot/LapisBot.csproj", "LapisBot/"]
COPY ["LapisBot.Domain/LapisBot.Domain.csproj", "LapisBot.Domain/"]
COPY ["LapisBot.Infrastructure/LapisBot.Infrastructure.csproj", "LapisBot.Infrastructure/"]
RUN dotnet restore "./LapisBot/./LapisBot.csproj"
COPY . .
WORKDIR "/src/LapisBot"
RUN dotnet build "./LapisBot.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./LapisBot.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
RUN ln -sf /usr/local/lib/libdave.so /app/libdave.so
ENTRYPOINT ["dotnet", "LapisBot.dll"]