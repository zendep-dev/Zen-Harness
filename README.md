# Zen-Harness

**A minimalistic AI harness for the terminal, built with C# and .NET 10.**

Zen-Harness connects to an OpenAI-compatible chat API, streams responses, and can use a small set of tools inside the directory where it was started. It has no runtime package dependencies and publishes as a Native AOT executable.

## Features

- Streaming chat and runtime model selection.
- File reading and search, read-only Git inspection, confirmed file writes and command execution.
- Workspace-bound tools with traversal, symlink, sensitive-path, argument-size, and process-time limits.
- Tool confirmations by default. `/trust on` persists an opt-in no-confirmation policy for the current workspace; it warns at startup and can be turned off with `/trust off`.
- Local resumable sessions and `/compact` to summarize older context and reduce future request tokens.
- User-created agent profiles that share the same tool and approval policy.
- Native AOT release targets for Windows x64, Linux x64/ARM64, and macOS Intel/Apple Silicon.

## Quick Start

Set the provider endpoint and key in the environment. Values are never written to session or settings files.

```sh
export AI_BASE_URL="..."
export AI_API_KEY="..."
export AI_MODEL="..." # optional
./zen-harness
```

The endpoint should use HTTPS. For an explicit local development server, HTTP is accepted. The app disables redirects so authorization headers cannot be forwarded to another host.

## Commands

| Command | Action |
| --- | --- |
| `/model list` | Fetch available models from the provider |
| `/model <id>` | Switch the current session model |
| `/compact` | Summarize older conversation history |
| `/session` | Show current session details |
| `/trust` | Show the workspace confirmation policy |
| `/trust on` | Warn and enable persistent no-confirmation mode |
| `/trust off` | Restore confirmations |
| `/agent create <name> <instructions>` | Create a reusable agent profile |
| `/agent list` | List profiles |
| `/agent use <name\|default>` | Select an agent profile |
| `/agent run <name> <task>` | Start a separate resumable agent session |
| `/exit` | Exit and print the resume command |

Resume a session from its original workspace:

```sh
zen-harness -continue <session-id>
```

## Tool Safety

The model does not receive unrestricted filesystem or process access. File tools are limited to the launch directory, reject symlinks and sensitive names, and cap file sizes. Commands are started directly without a shell interpreter, with a 30-second timeout and a reduced child-process environment. Shell execution and file writes ask for approval unless the persistent workspace-scoped trust option is enabled. Even in trust mode, path restrictions remain active.

Prompts, responses, and tool results are stored locally under `~/.zen-harness/sessions` so sessions can be resumed. They are not encrypted. API keys and provider URLs are not stored there. Protect the local account and session directory accordingly.

## Build and Test

```sh
dotnet build
dotnet test
```

Native AOT publishing requires the platform's native toolchain. CI builds and smoke-tests the supported release matrix.

## Install From Releases

Download the `.tar.gz` archive for your system from the [Releases](https://github.com/zendep-dev/Zen-Harness/releases) page. Every archive contains both `zen` and `zen-harness`, plus `README.md` and `LICENSE`.

| System | Archive suffix |
| --- | --- |
| Windows x64 | `win-x64.tar.gz` |
| Linux x64 | `linux-x64.tar.gz` |
| Linux ARM64 | `linux-arm64.tar.gz` |
| macOS Intel | `macos-x64.tar.gz` |
| macOS Apple Silicon | `macos-arm64.tar.gz` |

On macOS or Linux, extract the archive into `~/.local/bin` or another directory on your `PATH`:

```sh
mkdir -p "$HOME/.local/bin"
tar -xzf zen-harness-v1.0.0-<platform>.tar.gz -C "$HOME/.local/bin"
export PATH="$HOME/.local/bin:$PATH"
zen
```

Examples:

```sh
# macOS Apple Silicon
tar -xzf zen-harness-v1.0.0-macos-arm64.tar.gz -C "$HOME/.local/bin"

# macOS Intel
tar -xzf zen-harness-v1.0.0-macos-x64.tar.gz -C "$HOME/.local/bin"

# Linux x64
tar -xzf zen-harness-v1.0.0-linux-x64.tar.gz -C "$HOME/.local/bin"

# Linux ARM64
tar -xzf zen-harness-v1.0.0-linux-arm64.tar.gz -C "$HOME/.local/bin"
```

On Windows x64, extract `zen-harness-v1.0.0-win-x64.tar.gz` with an archive tool, add the extracted directory to the user `PATH`, then run `zen.exe` or `zen-harness.exe`.

PowerShell example:

```powershell
New-Item -ItemType Directory -Force "$HOME\bin" | Out-Null
tar -xzf .\zen-harness-v1.0.0-win-x64.tar.gz -C "$HOME\bin"
$env:Path = "$HOME\bin;" + $env:Path
zen.exe
```

GitHub also provides automatically generated source archives on the release page, and the complete source remains available in the repository.

## Install Script

On macOS or Linux, the included `install.sh` detects the current architecture, downloads the matching release archive, verifies its SHA-256 checksum, and installs both command names into `~/.local/bin`:

```sh
./install.sh v1.0.0
```

## Build From Source

Building from source requires the .NET 10 SDK and the native toolchain for the target platform:

```sh
dotnet restore
dotnet test
```

Publish a Native AOT binary for the current or another platform with the matching RID:

| Target | Command |
| --- | --- |
| macOS Apple Silicon | `dotnet publish -c Release -r osx-arm64 -o publish` |
| macOS Intel | `dotnet publish -c Release -r osx-x64 -o publish` |
| Linux x64 | `dotnet publish -c Release -r linux-x64 -o publish` |
| Linux ARM64 | `dotnet publish -c Release -r linux-arm64 -o publish` |
| Windows x64 | `dotnet publish -c Release -r win-x64 -o publish` |

Native AOT publishing requires the target platform's native toolchain, including C/C++ linker tools. Cross-platform publishing may require a matching SDK/toolchain or a build runner for the target OS.

The terminal context indicator uses model metadata from the configured API when available, then falls back to the public models.dev catalog. For private, local, or unlisted models, set `AI_CONTEXT_LIMIT` to the model's context-window size; without metadata the UI reports the limit as unknown rather than guessing.

## Docker

The Linux image is published as a multi-architecture image for `linux/amd64` and `linux/arm64`. Mount the desired project directory as the working directory and pass credentials as runtime environment variables; do not bake them into the image.

```sh
docker run --rm -it -v "$PWD:/workspace" -w /workspace \
  -e AI_BASE_URL -e AI_API_KEY -e AI_MODEL \
  ghcr.io/zendep-dev/zen-harness:<version>
```

## Scope

Zen-Harness v1 does not load third-party plugins or MCP servers. Agent profiles are instruction presets; `/agent run` starts a separate sequential session, not a concurrent background worker.
