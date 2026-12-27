FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
RUN apt-get update \
    && apt-get install -y --no-install-recommends clang gcc libc6-dev zlib1g-dev \
    && rm -rf /var/lib/apt/lists/*
COPY . .
ARG TARGETARCH
RUN case "$TARGETARCH" in \
      amd64) rid=linux-x64 ;; \
      arm64) rid=linux-arm64 ;; \
      *) echo "Unsupported TARGETARCH: $TARGETARCH" >&2; exit 1 ;; \
    esac \
    && dotnet publish zen-harness.csproj -c Release -r "$rid" -o /out

FROM debian:bookworm-slim
RUN useradd --create-home --uid 10001 zen
COPY --from=build /out/Zen-Harness /usr/local/bin/zen-harness
RUN ln -s /usr/local/bin/zen-harness /usr/local/bin/zen && mkdir -p /workspace && chown zen:zen /workspace
USER zen
WORKDIR /workspace
ENTRYPOINT ["zen-harness"]
