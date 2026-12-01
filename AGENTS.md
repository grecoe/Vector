# Vector contributor guidance

Vector is a standalone .NET 10 Windows Forms learning application for Azure AI
Search and Azure OpenAI embeddings. Keep the desktop UI thin and data operations
in `src\Vector.Core`. Use official Azure SDKs, explicit developer credentials,
and focused MSTest coverage. Ask before adding dependencies.

Run from the repository root:

```powershell
dotnet build Vector.slnx -c Release
dotnet test Vector.slnx -c Release
dotnet format Vector.slnx --verify-no-changes
az bicep build --file infra\main.bicep --stdout > $null
```

Never delete or replace an existing index to make its schema match. Preserve the
embedding model/version/dimension contract for both inserts and queries. Keep
network operations asynchronous and cancellation-aware. Errors must be visible
and actionable without logging user text, credentials, or raw provider errors.

This repository is public. `.mcp.json` and `agency.toml` are deliberately
unignored LOCAL-ONLY machine configuration: never stage, commit, or push them.
Use explicit file paths when staging; never stage everything. Keep actual Azure
identifiers and endpoints in ignored local settings/parameters, with placeholders
in public examples. Do not copy internal documentation or other AI assets here.

Local implementation does not authorize Azure deployment, billable API calls,
resource/role changes, commits, or pushes. Obtain explicit approval for each.
