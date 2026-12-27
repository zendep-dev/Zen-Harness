# Zen-Harness v0.1.1

Zen-Harness is a minimalistic, lightweight AI harness for the terminal, built with C#. No third-party packages.

## Run

```sh
export AI_BASE_URL="..."
export AI_API_KEY="..."
export AI_MODEL="..." # optional
dotnet run
```

`AI_BASE_URL` may include `/v1`; otherwise `/v1` is appended automatically.
Use `/model list` to fetch models from `GET /v1/models`, `/model <id>` to
switch models for this run, and `/exit` to quit.

The API key is read from the process environment and never written to disk or
printed by the application. HTTPS is recommended. Redirects are disabled so
authorization headers are not forwarded to a different host. Prompts and
responses remain in memory for the current run only.
