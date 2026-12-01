# Vector

A small .NET 10 Windows Forms app for learning Azure AI Search as a vector
database. Add a title and short text, browse stored documents, and find the five
closest matches to a query. Import folders of Markdown or plain text, including
subfolders. Azure OpenAI generates embeddings; Azure AI Search stores the text and
vectors. This is a standalone desktop app, not a web service or a chat/RAG system.

**Cost boundary:** Search is Free-only. Azure OpenAI embeddings are metered.
Building or starting the app does not deploy resources or call Azure. Initialize
index, Add document, Import folder, Refresh, and Find similar make explicit network
calls. Only Add document, Import folder and Find similar request metered embeddings.
Obtain approval before deployment or billable calls in a shared subscription.

## Prerequisites

- Windows and the .NET 10 SDK (Visual Studio with .NET desktop development is optional).
- Azure CLI and its Bicep component for provisioning.
- An Azure subscription permitting public endpoints with Entra ID/RBAC,
  an available Free Search service, and regional Azure OpenAI capacity.
- The resource tenant's user identity, and permission to create resources and
  role assignments. Contributor alone cannot grant the required roles.

## Project layout

| Path | Responsibility |
| --- | --- |
| `src\Vector.App` | Windows Forms UI, local settings, confirmation and progress |
| `src\Vector.Core` | Shared validation, text chunking, resumable import, Azure credentials and SDK operations |
| `tests\Vector.Core.Tests` | MSTest coverage using synthetic input and fake Azure responses |
| `infra` | Bicep resources, service-scoped user roles and placeholder deployment parameters |

## Build and run locally

From the repository root in PowerShell:

```powershell
dotnet build Vector.slnx -c Release
dotnet test Vector.slnx -c Release
dotnet format Vector.slnx --verify-no-changes
az bicep build --file infra\main.bicep --stdout > $null
```

Before using Azure, create local settings on first setup. Do not overwrite an
existing configured local file:

```powershell
if (-not (Test-Path src\Vector.App\appsettings.local.json)) {
    Copy-Item src\Vector.App\appsettings.example.json src\Vector.App\appsettings.local.json
}
```

Replace every placeholder in the local copy. Use your Entra tenant GUID, Search
resource root, OpenAI resource root, index name, and embedding deployment name.
The OpenAI endpoint is `https://<account>.openai.azure.com/`, **not** an
`/openai/v1` URL. The example's all-zero tenant intentionally fails validation.
Use the deployment outputs for endpoints; resource names must already exist
before Initialize can succeed.

```powershell
az login --tenant <tenant-id>
az account set --subscription <subscription-id>
dotnet run --project src\Vector.App -c Release
```

The app loads `appsettings.local.json` beside its executable, independent of the
working directory. Building/running copies the source local settings into that
output directory. After editing source settings, rerun `dotnet run`; **Reload
settings** reads the output copy. Published output deliberately excludes the
local settings file: supply it separately when running a published app.

`CredentialSource` is `AzureCli` by default. Alternatively, sign into Visual Studio
with the intended Azure account (Tools > Options > Azure Service Authentication)
and select `VisualStudio` in settings or the app's dropdown. Selection is explicit:
there is no credential-chain fallback, app secret, API key, or automatic use of
your Windows login. Both credential sources are constrained to the configured
tenant. After switching accounts, reload settings to rebuild clients. Connection
changes clear index readiness, previous results, and any prepared upload retry.

## Provisioning: separate, deliberate step

`infra\main.bicep` targets an **existing resource group** and defines:

| Resource or role | Purpose |
| --- | --- |
| Azure AI Search, `free` SKU | Text and vector storage; no paid fallback |
| Azure OpenAI, `S0` account | Keyless embedding endpoint |
| System-assigned identity on the OpenAI account | Resource identity for environments whose policies require it; not the desktop user's credential |
| Regional `Standard` embedding deployment | `text-embedding-3-small`, version `1`, 1,536 dimensions, `NoAutoUpgrade` |
| Search Service Contributor on Search | The selected user can create/verify the index schema |
| Search Index Data Contributor on Search | The selected user can read and write documents |
| Cognitive Services OpenAI User on OpenAI | The selected user can generate embeddings |

Both services have public endpoints and local/key authentication disabled. Public
does not mean anonymous: requests require Entra tokens and the appropriate roles.
Search Index Data Contributor already includes read access; an extra Reader role
is unnecessary. Owner/Contributor management rights alone do not grant document
access through RBAC. The desktop user calls both services directly; no Search
managed identity or application registration is needed.

The template creates the three direct service-level role assignments above for
`userPrincipalId`. It does not remove existing assignments or inherited access,
and it does not make the services exclusively accessible to one user. The OpenAI
resource identity receives no role assignments from this template.

The initialization role is broader than ordinary document access. Grant it only
to a trusted developer; remove it if index administration is later separated from
normal app use. The starter verifies the schema with that role on each session's
Initialize action.

Before deployment, verify subscription-wide Free availability, regional feature
support, provider registration, model/version availability, supported capacity,
quota, policy, globally unique names, and resource/role-write permissions. Compilation
does not establish these facts. Stop if a gate fails; do not silently use Basic,
another region/model, API keys, or a policy exception. `embeddingCapacity` is
required: the example's `1` is a proposed small allocation to validate, not a
guaranteed supported minimum or spending cap. Azure budgets/alerts are configured
separately. Pinning a model version does not make it available past retirement.

`location` selects the OpenAI account and model-deployment region and defaults to
the resource group's region. Optional `searchLocation` selects the Search region
and defaults to `location`. The example sets `location` to `eastus2` and omits
`searchLocation`, so both initially use the same sample region. This is not a
guarantee of regional capacity. If separately approved, add `searchLocation` to
your local parameters to place Search elsewhere; using different regions can
increase latency and data-transfer charges.

Copy `infra\main.parameters.example.json` to `infra\main.parameters.local.json`
and fill it in. `userPrincipalId` is the user's **object ID in the resource tenant**,
not an email, tenant ID, or application/client ID. One way to inspect it after
signing into the intended tenant is `az ad signed-in-user show --query id -o tsv`.
Keep actual identifiers and deployment outputs local.

`searchServiceName` and `openAIAccountName` take resource **names only**, not URLs.
The placeholder names and all-zero user object ID must be replaced in the local
copy. HTTPS endpoints for the app come from deployment outputs, not these name
parameters. `embeddingCapacity` is an Azure throughput allocation, not the app's
concurrent-chunk count; a low allocation can throttle even a parallel import.

Only after reviewing and approving the target, costs, and role grants:

```powershell
az deployment group validate --subscription <subscription-id> --resource-group <existing-rg> --template-file infra\main.bicep --parameters '@infra\main.parameters.local.json'
az deployment group what-if --subscription <subscription-id> --resource-group <existing-rg> --template-file infra\main.bicep --parameters '@infra\main.parameters.local.json'
az deployment group create --subscription <subscription-id> --resource-group <existing-rg> --template-file infra\main.bicep --parameters '@infra\main.parameters.local.json'
```

Read `searchEndpoint`, `openAIEndpoint`, and `embeddingDeployment` from outputs into
local app settings. Role assignments can take time to propagate. A 403 can also
mean wrong account/tenant, network restrictions, or policy: verify those before
retrying. A failed deployment might have created some resources; inspect its
operations rather than blindly deleting a resource group or assuming rollback.

## Using the app

1. **Initialize index** creates an absent index or verifies an existing one. It
   never deletes, replaces, or updates a mismatched index. A concurrent create
   conflict triggers a read and verification. Use a new index name or plan an
   explicit reindex if the schema/model changes.
2. **Add text** accepts a nonblank title and body. Their combined embedding input
   is `title + newline + body`, limited to 4,000 UTF-8 bytes. Queries have the same
   byte limit. Oversized/invalid Unicode input is rejected without truncation or
   an embedding call. This is a conservative input budget, not exact token counting.
3. **Browse** returns 20 documents per page, newest UTC timestamp first with ID
   as tie-breaker. Select a row to read the full text below it. Refresh restarts
   paging. Concurrent writes can shift pages; this is not snapshot pagination.
   Browse caps at 100,000 documents and reports the cap if more exist.
4. **Similarity search** embeds your query with the same model and returns up to
   five nearest matches using HNSW/cosine. The displayed search score is a ranking
   value, not a confidence percentage or a raw cosine-distance readout.
5. **Import folder** lets you choose a directory and preview its files locally,
   recursively including subfolders. Only `.txt` and `.md` extensions are accepted
   (case-insensitive). Text must be valid UTF-8 (optional BOM), or BOM-marked
   UTF-16/UTF-32. Invalid encoding and binary/control characters other than tabs
   and line breaks are rejected, even with an accepted extension. Extension and
   text validation are not a general-purpose file-format or malware scanner.
   Links/junctions, unsupported files and blank files are reported as skipped.
   Unreadable files are reported; an unreadable directory aborts the preview.
   The preview holds a snapshot in memory, capped at 32 MiB of candidate file
   bytes; choose a smaller folder if this limit is exceeded. No partial preview
   from that scan is offered for upload.

   Large files are split without breaking Unicode characters, accounting for the
   relative-path/part-number title in each 4,000-byte embedding input. Blank-only
   chunks are omitted. Chunk titles identify their source file and part; no index
   schema change is needed. This is byte-bounded chunking, not semantic chunking.
   Review the accepted-file/chunk counts and skipped reasons, then **Import / retry
   folder** and confirm the metered calls. Only send data you are permitted to place
   in the configured services. Files modified after preview are not reread.

   **Concurrent chunks** selects 1-10 chunks in flight, default 4. Each slot
   covers preparation, embedding and upload (including SDK retry waits); no
   dedicated thread is blocked waiting for network I/O. Progress counts confirmed
   chunks, which can finish out of order. Change concurrency between runs: Cancel,
   wait for outstanding workers to settle, adjust it, then **Resume import**.
   A failed worker stops further scheduling, cancels remaining workers and waits
   for them before exposing resume. Confirmed chunks are skipped, and each pending
   prepared document retains its own ID/vector for retry. Even if no chunk is
   confirmed yet, **Import / retry folder** retries those pending documents.
   Closing the app, changing credentials, reloading settings or replacing the
   preview discards in-memory progress. A new import generates new IDs and can
   duplicate previous uploads. No durable import
   history, deduplication, deletion, or rollback is provided.

   Concurrency is not a throughput quota. Azure OpenAI enforces the deployment's
   tokens/minute and requests/minute, including shorter request-rate windows.
   The existing SDK retry policies provide bounded transient retries; the importer
   adds no extra retry loop. On sustained 429/503 failures, reduce concurrency
   before resuming and review the deployment's quota allocation. Increasing
   allocation requires separate approval; the app never changes it. More concurrent
   calls can increase the rate of metered usage, not the deployment's quota.
   Free Search uses shared throughput and has a 50 MB storage limit, so its indexing
   throttling and storage limits also apply. See [Azure OpenAI rate limits](https://learn.microsoft.com/azure/foundry/openai/how-to/quota#understanding-rate-limits)
   and [Search limits](https://learn.microsoft.com/azure/search/search-limits-quotas-capacity).

Upload confirmation and search visibility are different: newly uploaded documents
can take time to appear. Every indexing result is checked, including HTTP 207
document failures. After a failed/interrupted upload, **Retry same document**
reuses the in-memory ID, timestamp, text, and vector; it does not embed again.
Cancel or a timeout cannot roll back a write that reached Search. Editing text,
reloading settings, or closing the app discards the prepared retry, so inspect
Browse before adding that text again. There is no durable offline queue.

The index uses a declared `te3s-v1-1536-cosine` profile to prevent accidental schema
reuse. Equal dimensions alone do not establish equal embedding models. The app
cannot detect every external deployment change from an embedding response: keep
the deployment on the pinned model/version, and explicitly reindex if it changes.
Vectors are excluded from document retrieval and the result grids; original text
remains stored. Only send data you are permitted to place in the selected services.

## AI tools and public-repository safety

Root `AGENTS.md` and `.github\copilot-instructions.md` contain standalone project
guidance. No extra repository-specific skills, agents, prompts, or hooks are needed.

MCP tools are optional development aids; the desktop app does not depend on them.
The public `.mcp.example.json` uses only official public HTTP endpoints. It requires
neither Agency nor a local MCP package installation:

| Server | Endpoint | Access requirements |
| --- | --- | --- |
| Microsoft Learn | `https://learn.microsoft.com/api/mcp` | Public documentation; no authentication |
| Azure DevOps | `https://mcp.dev.azure.com/` | Microsoft Entra sign-in, an Entra-backed Azure DevOps organization, and the user's project/resource permissions |

The ADO endpoint intentionally specifies no organization or project. Supply your
own organization as context when using ADO tools; no Microsoft-internal organization
is assumed. The remote server does not support standalone Microsoft-account (MSA)
organizations. If you have no eligible ADO organization, omit the `ado` entry from
your local copy; Microsoft Learn remains independently usable. See the official
[ADO remote MCP setup](https://learn.microsoft.com/azure/devops/mcp-server/remote-mcp-server?view=azure-devops)
and [Learn MCP documentation](https://learn.microsoft.com/training/support/mcp).

For GitHub Copilot CLI, create the workspace configuration from the public example
without overwriting an existing local file:

```powershell
if (-not (Test-Path .mcp.json)) {
    Copy-Item .mcp.example.json .mcp.json
}
copilot
```

Review an existing `.mcp.json` separately if you want to migrate older settings.
Approve workspace trust when prompted; Copilot CLI reads `.mcp.json` only in a
trusted folder. Do not approve all tools merely to trust the folder. Remote ADO
authentication uses the client's browser OAuth flow; follow its sign-in prompt
or use `/mcp auth ado` in Copilot CLI when requested. Do not put tokens, keys or
client secrets in the JSON file. Other MCP clients might require a different
configuration location/schema and their own supported authentication setup.

`.mcp.json` and `agency.toml` remain **deliberately unignored local-only files**:
never stage, commit or push them. Agency is not required for this public setup;
an existing local `agency.toml` is optional machine configuration and remains
unchanged. Publish the generic `.mcp.example.json`, not a machine-customized copy.
Do not run `git add .`, `git add -A`, or commit-all here. Review changes and stage
only explicit public-safe source paths if publication is requested. Actual app
settings, local infrastructure parameters, and build outputs are ignored.

No corporate MCP endpoints or Agency launchers are included in the public example.
Do not copy internal documentation or other AI assets into the repository. Local
user/plugin configuration and service permissions can still affect available tools.
`copilot mcp list` shows configured servers; it does not prove that authentication
or individual service operations are authorized.

## Verification boundaries and next refinements

Tests use local temporary files, in-memory HTTP handlers and synthetic documents;
they do not contact Azure. They cover input bounds, recursive text-only import
validation, Unicode chunking, import
cancellation/resume, safe errors, schema verification/create races, indexing results and
same-document retries, top/skip paging/service continuations, and vector-query
mapping. Release build and Bicep compilation are offline checks, not proof of a
successful Azure deployment.

After separately approved deployment, initialize twice, add a non-sensitive sample,
refresh Browse, insert enough samples to exercise multiple pages if desired, run a
similarity query, and confirm safe authentication/403 behavior. Embedding calls in
that smoke test are metered. No Azure resource or index is deleted automatically.

Deferred: semantic chunking, persistent import history/deduplication, edit/delete,
chat/RAG, semantic ranking, hybrid tuning, production hosting, private endpoints,
CI, installers, and durable retries.

## Official references

- [Search RBAC](https://learn.microsoft.com/azure/search/search-security-rbac)
- [Vector index creation](https://learn.microsoft.com/azure/search/vector-search-how-to-create-index)
- [Embedding models and limits](https://learn.microsoft.com/azure/foundry/openai/how-to/embeddings)
- [Azure OpenAI .NET client](https://learn.microsoft.com/dotnet/api/overview/azure/ai.openai-readme?view=azure-dotnet)
- [Search Bicep schema](https://learn.microsoft.com/azure/templates/microsoft.search/2025-05-01/searchservices)
- [Model deployment Bicep schema](https://learn.microsoft.com/azure/templates/microsoft.cognitiveservices/2025-06-01/accounts/deployments)

## Appendix A: From text to the vector database

An embedding represents text as a list of numbers that can be compared for
similarity. In this app, each document or imported chunk gets a **1,536-number
vector**. Azure AI Search stores both that vector and the original readable text;
its HNSW vector index uses cosine similarity to find nearby vectors. See
[`PreparedDocument.ToSearchDocument`](src/Vector.Core/DocumentInput.cs#L85) and
[`IndexContract.Create`](src/Vector.Core/IndexContract.cs#L10).

First, **Initialize index** creates an absent index or verifies the existing schema
and embedding contract; it never replaces an incompatible index. The app calls
OpenAI and Search directly using the selected Azure CLI or Visual Studio Entra
credential, not an API key. See
[`VectorWorkspace.Connect / InitializeAsync`](src/Vector.Core/VectorWorkspace.cs#L23).

```mermaid
flowchart TD
    accTitle: How Vector embeds text and uploads it to Azure AI Search
    accDescr: Manual text and approved text-file chunks share input validation, metered embedding generation, vector validation and Search upload. Failed uploads retain their prepared IDs and vectors for retry without embedding again.

    manual["Enter a title and text<br>Click Add document"]
    folder["Choose a folder<br>including subfolders"]
    scan["Read .txt and .md only<br>Reject binary or invalid text<br>Split large text into chunks"]
    preview["Review local file and chunk preview<br>Confirm metered import"]
    validate{"Valid title + newline + content?<br>At most 4,000 UTF-8 bytes"}
    reject["Reject input locally<br>No embedding call"]
    embed["Azure OpenAI embedding deployment<br>text-embedding-3-small v1<br>Metered call"]
    prepared["Validate 1,536 finite numbers<br>Keep prepared document in memory:<br>ID, title, content, UTC time, vector"]
    embedError["Report embedding or vector error<br>No Search upload for this chunk"]
    upload["Azure Search SDK<br>Upload prepared document"]
    index[("Azure AI Search index<br>Original text + vector")]
    confirmed{"Per-document result<br>confirms success?"}
    complete["Mark chunk confirmed<br>Refresh Browse after indexing"]
    retry["Report error; retain prepared document<br>A submitted write may already exist"]

    manual --> validate
    folder --> scan --> preview --> validate
    validate -->|No| reject
    validate -->|Yes| embed
    embed -->|Embedding returned| prepared
    embed -.->|Request fails| embedError
    prepared -.->|Invalid vector| embedError
    prepared -->|Valid vector| upload
    upload -->|ID, title, content, createdAt, vector| index
    index -->|Indexing response| confirmed
    confirmed -->|Yes| complete
    confirmed -->|No| retry
    upload -.->|Network failure or cancellation| retry
    retry -->|User retries or resumes: same ID and vector| upload

    classDef default fill:#2d333b,stroke:#6d5dfc,color:#e6edf3
    linkStyle default stroke:#8b949e
```

The file route reads a **local snapshot**, not an upload of the original file.
Each accepted chunk becomes a separate Search document titled with its relative
file path and part number. Validation counts the title, newline and chunk together
against the 4,000-byte limit. See
[`FolderImport.ScanAsync / Split`](src/Vector.Core/FolderImport.cs#L29) and
[`DocumentInput.Compose`](src/Vector.Core/DocumentInput.cs#L12).

Folder import runs up to the selected **1-10 chunks concurrently** (default 4),
so different chunks can occupy different stages of the diagram at once. The UI
requires confirmation before these metered embedding calls. A confirmed upload
is not necessarily immediately visible to queries. See
[`MainForm.ImportFolderAsync`](src/Vector.App/MainForm.cs#L207).

The solid retry loop is a **user-initiated retry or Resume**, not an unlimited
automatic loop. It reuses the already prepared ID, text and vector, avoiding a
second embedding call for that prepared chunk. Resume skips confirmed chunks;
closing the app or reloading settings loses this in-memory state. Every upload's
individual indexing result is checked before success is recorded. See
[`VectorWorkspace.PrepareAsync / UploadAsync`](src/Vector.Core/VectorWorkspace.cs#L70)
and [`FolderImportSession.RunAsync`](src/Vector.Core/FolderImport.cs#L215).