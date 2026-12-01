# Vector

Follow root `AGENTS.md` for architecture, commands, and publication boundaries.
Build small, readable C# changes using .NET 10, nullable types, standard WinForms,
the approved Azure SDKs, and built-in JSON. Reuse shared validation and index
contracts instead of duplicating them in the UI. Add focused behavioral tests.

Use Entra ID/RBAC only: Azure CLI by default or Visual Studio explicitly. Never
add keys, secrets, or silent credential fallbacks. Search remains Free-only;
request approval before any paid-tier alternative. Azure OpenAI calls are metered.

The public repository must not contain corporate MCP configuration or real local
Azure settings. `.mcp.json` and `agency.toml` stay unignored and uncommitted locally.
Do not enable additional plugins, copy other AI assets, or change global settings.
