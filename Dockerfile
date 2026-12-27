FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
ARG TARGETARCH
RUN if [ "$TARGETARCH" = "amd64" ]; then rid=linux-x64; else rid=linux-arm64; fi \
    && dotnet publish zen-harness.csproj -c Release -r "$rid" -o /out

FROM debian:bookworm-slim
RUN useradd --create-home --uid 10001 zen
COPY --from=build /out/Zen-Harness /usr/local/bin/zen-harness
RUN ln -s /usr/local/bin/zen-harness /usr/local/bin/zen && mkdir -p /workspace && chown zen:zen /workspace
USER zen
WORKDIR /workspace
ENTRYPOINT ["zen-harness"]
