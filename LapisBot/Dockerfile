#See https://aka.ms/customizecontainer to learn how to customize your debug container and how Visual Studio uses this Dockerfile to build your images for faster debugging.

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS base
USER root
RUN apt-get update && apt-get install -y --no-install-recommends \
    ffmpeg \
    python3 \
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
         DENO_ZIP="deno-aarch64-unknown-linux-gnu.zip"; \
       else \
         DENO_ZIP="deno-x86_64-unknown-linux-gnu.zip"; \
       fi \
    && curl -fsSL "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp" -o /usr/local/bin/yt-dlp \
    && chmod a+rx /usr/local/bin/yt-dlp \
    && curl -fsSL "https://github.com/denoland/deno/releases/latest/download/${DENO_ZIP}" -o /tmp/deno.zip \
    && unzip -q -o /tmp/deno.zip -d /usr/local/bin deno \
    && chmod a+rx /usr/local/bin/deno \
    && rm -f /tmp/deno.zip \
    && ldconfig
USER app
WORKDIR /app

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
RUN apt-get update && apt-get install -y --no-install-recommends \
    gcc \
    libc6-dev \
    patchelf \
    ca-certificates \
    curl \
    unzip \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /out/dave \
    && ARCH="$(dpkg --print-architecture)" \
    && if [ "$ARCH" = "arm64" ]; then \
         DAVE_ZIP="libdave-Linux-ARM64-boringssl.zip"; \
       else \
         DAVE_ZIP="libdave-Linux-X64-boringssl.zip"; \
       fi \
    && DAVE_URL="$(curl -fsSL https://api.github.com/repos/discord/libdave/releases/latest | grep -oE "https://[^\"]+${DAVE_ZIP}" | head -n 1)" \
    && curl -fsSL "$DAVE_URL" -o /tmp/libdave.zip \
    && mkdir -p /tmp/libdave \
    && unzip -q -o /tmp/libdave.zip -d /tmp/libdave \
    && DAVE_SO="$(find /tmp/libdave -name 'libdave.so' -type f | head -n 1)" \
    && cp "$DAVE_SO" /out/dave/libdave_real.so \
    && patchelf --set-soname libdave_real.so /out/dave/libdave_real.so \
    && rm -rf /tmp/libdave /tmp/libdave.zip
WORKDIR /src
COPY ["LapisBot/LapisBot.csproj", "LapisBot/"]
COPY ["LapisBot.Domain/LapisBot.Domain.csproj", "LapisBot.Domain/"]
COPY ["LapisBot.Infrastructure/LapisBot.Infrastructure.csproj", "LapisBot.Infrastructure/"]
RUN dotnet restore "./LapisBot/./LapisBot.csproj"
COPY . .
RUN gcc -shared -fPIC -O2 "/src/LapisBot.Infrastructure/Music/Native/dave_shim.c" \
    -Wl,--no-as-needed /out/dave/libdave_real.so \
    -Wl,-rpath,'$ORIGIN' -Wl,-rpath,/usr/local/lib \
    -ldl -lpthread \
    -o /out/dave/libdave.so \
    && printf '%s\n' \
       '#include <assert.h>' \
       '#include <dlfcn.h>' \
       'int main(void) {' \
       '  void* h = dlopen("/out/dave/libdave.so", RTLD_NOW);' \
       '  assert(h != 0);' \
       '  assert(dlsym(h, "daveSessionInit") != 0);' \
       '  assert(dlsym(h, "daveSessionProcessWelcome") != 0);' \
       '  assert(dlsym(h, "daveSessionProcessProposals") != 0);' \
       '  assert(dlsym(h, "daveEncryptorEncrypt") != 0);' \
       '  assert(dlsym(h, "daveFree") != 0);' \
       '  void (*set_users)(const char*) = (void (*)(const char*))dlsym(h, "lapisDaveSetKnownUsers");' \
       '  void (*add_user)(const char*) = (void (*)(const char*))dlsym(h, "lapisDaveAddKnownUser");' \
       '  assert(set_users != 0);' \
       '  assert(add_user != 0);' \
       '  set_users("259860579961798668");' \
       '  add_user("256091004489170954");' \
       '  return 0;' \
       '}' > /tmp/test_shim.c \
    && gcc /tmp/test_shim.c -ldl -o /tmp/test_shim \
    && /tmp/test_shim \
    && rm -f /tmp/test_shim.c /tmp/test_shim
WORKDIR "/src/LapisBot"
RUN dotnet build "./LapisBot.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./LapisBot.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
USER root
WORKDIR /app
COPY --from=build /out/dave/libdave_real.so /usr/local/lib/libdave_real.so
COPY --from=build /out/dave/libdave.so /usr/local/lib/libdave.so
RUN ldconfig \
    && ln -sf /usr/local/lib/libdave_real.so /app/libdave_real.so \
    && ln -sf /usr/local/lib/libdave.so /app/libdave.so
COPY --from=publish /app/publish .
USER app
ENTRYPOINT ["dotnet", "LapisBot.dll"]
