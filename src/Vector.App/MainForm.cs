using System.Diagnostics;
using Vector.Core;

namespace Vector.App;

public sealed class MainForm : Form
{
    private readonly string settingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.local.json");
    private readonly ComboBox credential = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, AccessibleName = "Credential source" };
    private readonly Button reload = new() { Text = "&Reload settings", AutoSize = true };
    private readonly Button initialize = new() { Text = "&Initialize index", AutoSize = true };
    private readonly Button cancel = new() { Text = "&Cancel", AutoSize = true, Enabled = false };
    private readonly Button upload = new() { Text = "&Add document", AutoSize = true };
    private readonly Button refresh = new() { Text = "&Refresh", AutoSize = true };
    private readonly Button previous = new() { Text = "&Previous", AutoSize = true };
    private readonly Button next = new() { Text = "&Next", AutoSize = true };
    private readonly Button find = new() { Text = "&Find similar", AutoSize = true };
    private readonly TextBox title = new() { Dock = DockStyle.Fill, AccessibleName = "Document title", MaxLength = 0 };
    private readonly TextBox content = TextArea("Document text");
    private readonly TextBox query = new() { Dock = DockStyle.Fill, AccessibleName = "Similarity query", MaxLength = 0 };
    private readonly DataGridView browse = CreateGrid(false);
    private readonly DataGridView matches = CreateGrid(true);
    private readonly TextBox browseDetail = TextArea("Selected document text", true);
    private readonly TextBox matchDetail = TextArea("Selected matching document text", true);
    private readonly Label status = new() { Dock = DockStyle.Fill, AutoEllipsis = false, AccessibleName = "Operation status" };
    private readonly Label connection = new() { Dock = DockStyle.Fill, AutoEllipsis = true, AccessibleName = "Connection details" };
    private readonly Label pageLabel = new() { AutoSize = true, Padding = new Padding(6), Text = "Page 1" };
    private VectorOptions? options;
    private VectorWorkspace? workspace;
    private PreparedDocument? pending;
    private CancellationTokenSource? operation;
    private bool ready;
    private bool settingCredential;
    private bool hasNext;
    private int page;

    public MainForm()
    {
        Text = "Vector - Azure AI Search";
        Size = new Size(1000, 780);
        MinimumSize = new Size(760, 650);
        AutoScaleMode = AutoScaleMode.Dpi;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 5, ColumnCount = 1, Padding = new Padding(12) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));
        var toolbar = Flow(new Label { Text = "Sign in using:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) }, credential, reload, initialize, cancel);
        credential.Items.AddRange([CredentialSource.AzureCli, CredentialSource.VisualStudio]);
        root.Controls.Add(toolbar);
        root.Controls.Add(connection);
        root.Controls.Add(new Label
        {
            Text = "Initialize verifies or creates the index. Add and Find similar make metered Azure OpenAI calls. Text limit: 4,000 UTF-8 bytes.",
            AutoSize = true,
            MaximumSize = new Size(900, 0),
            Padding = new Padding(0, 4, 0, 10)
        });
        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(AddPage());
        tabs.TabPages.Add(BrowsePage());
        tabs.TabPages.Add(SearchPage());
        root.Controls.Add(tabs);
        root.Controls.Add(status);
        Controls.Add(root);

        reload.Click += (_, _) => LoadSettings();
        credential.SelectedIndexChanged += (_, _) =>
        {
            if (!settingCredential && options is not null && credential.SelectedItem is CredentialSource source)
            {
                options = options with { CredentialSource = source };
                ResetConnection();
            }
        };
        initialize.Click += async (_, _) => await RunAsync(async token =>
        {
            ready = false;
            await Current.InitializeAsync(token);
            token.ThrowIfCancellationRequested();
            ready = true;
            return "Index verified and ready. Existing indexes are never replaced.";
        });
        upload.Click += async (_, _) => await RunAsync(async token =>
        {
            pending ??= await Current.PrepareAsync(title.Text, content.Text, token);
            token.ThrowIfCancellationRequested();
            await Current.UploadAsync(pending, token);
            token.ThrowIfCancellationRequested();
            var id = pending.Id;
            pending = null;
            ResetBrowse();
            return $"Upload confirmed: {id}. Search visibility can lag; refresh Browse shortly. Text is retained for your reference.";
        });
        refresh.Click += async (_, _) => await LoadPageAsync(0);
        previous.Click += async (_, _) => await LoadPageAsync(page - 1);
        next.Click += async (_, _) => await LoadPageAsync(page + 1);
        find.Click += async (_, _) => await RunAsync(async token =>
        {
            var rows = await Current.FindSimilarAsync(query.Text, token);
            token.ThrowIfCancellationRequested();
            matches.DataSource = rows.ToList();
            return rows.Count == 0 ? "No matching documents. Add documents first or wait for indexing visibility." : $"Found {rows.Count} nearest matches. Scores are search ranking values, not confidence percentages.";
        });
        cancel.Click += (_, _) => operation?.Cancel();
        title.TextChanged += (_, _) => InvalidatePreparedDocument();
        content.TextChanged += (_, _) => InvalidatePreparedDocument();
        FormClosing += (_, _) => operation?.Cancel();
        LoadSettings();
    }

    private VectorWorkspace Current => workspace ?? throw new UserFacingException("Load valid local settings first.");

    private TabPage AddPage()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 5, ColumnCount = 1, Padding = new Padding(8) };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(new Label { Text = "&Title", AutoSize = true });
        panel.Controls.Add(title);
        panel.Controls.Add(new Label { Text = "Document te&xt (title and text share the byte limit)", AutoSize = true });
        panel.Controls.Add(content);
        panel.Controls.Add(upload);
        var tab = new TabPage("Add text");
        tab.Controls.Add(panel);
        return tab;
    }

    private TabPage BrowsePage()
    {
        var tab = new TabPage("Browse");
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(Flow(refresh, previous, next, pageLabel));
        panel.Controls.Add(ResultView(browse, browseDetail));
        tab.Controls.Add(panel);
        return tab;
    }

    private TabPage SearchPage()
    {
        var tab = new TabPage("Similarity search");
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1 };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(new Label { Text = "&Query", AutoSize = true });
        panel.Controls.Add(query);
        panel.Controls.Add(find);
        panel.Controls.Add(ResultView(matches, matchDetail));
        tab.Controls.Add(panel);
        return tab;
    }

    private static SplitContainer ResultView(DataGridView grid, TextBox detail)
    {
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Size = new Size(700, 400), SplitterDistance = 230 };
        split.Panel1.Controls.Add(grid);
        split.Panel2.Controls.Add(detail);
        grid.SelectionChanged += (_, _) => detail.Text = grid.CurrentRow?.DataBoundItem is DocumentRow row ? row.Content : "";
        return split;
    }

    private static DataGridView CreateGrid(bool showScore)
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AutoGenerateColumns = false,
            MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AccessibleName = showScore ? "Similarity matches" : "Stored documents",
            RowHeadersVisible = false
        };
        foreach (var name in showScore ? new[] { "Title", "Score", "CreatedAt", "Id" } : new[] { "Title", "CreatedAt", "Id" })
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                DataPropertyName = name,
                HeaderText = name == "CreatedAt" ? "Created (UTC)" : name,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
        }

        return grid;
    }

    private static TextBox TextArea(string name, bool readOnly = false) => new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ScrollBars = ScrollBars.Vertical,
        ReadOnly = readOnly,
        AccessibleName = name,
        AcceptsReturn = true,
        MaxLength = 0
    };

    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        panel.Controls.AddRange(controls);
        return panel;
    }

    private void LoadSettings()
    {
        try
        {
            options = VectorOptions.Load(settingsPath);
            settingCredential = true;
            credential.SelectedItem = options.CredentialSource;
            ResetConnection();
        }
        catch (Exception error)
        {
            options = null;
            workspace = null;
            ready = false;
            pending = null;
            ResetBrowse();
            matches.DataSource = null;
            connection.Text = $"Settings: {settingsPath}";
            ShowError(error);
        }
        finally
        {
            settingCredential = false;
            UpdateControls();
        }
    }

    private void ResetConnection()
    {
        operation?.Cancel();
        ready = false;
        pending = null;
        ResetBrowse();
        matches.DataSource = null;
        workspace = VectorWorkspace.Connect(options ?? throw new UserFacingException("Load settings first."));
        connection.Text = $"{options.SearchEndpoint} | {options.IndexName}\nSettings: {settingsPath}";
        status.ForeColor = SystemColors.ControlText;
        status.Text = "Settings loaded. No Azure call has been made. Initialize index when your resources and user roles are ready.";
        UpdateControls();
    }

    private void ResetBrowse()
    {
        page = 0;
        hasNext = false;
        browse.DataSource = null;
        pageLabel.Text = "Page 1";
    }

    private void InvalidatePreparedDocument()
    {
        if (pending is not null)
        {
            pending = null;
            status.Text = "Text changed. A subsequent Add prepares a new document; a previous interrupted upload might already exist. Check Browse first.";
        }

        UpdateControls();
    }

    private Task LoadPageAsync(int target) => RunAsync(async token =>
    {
        var result = await Current.BrowseAsync(target, token);
        token.ThrowIfCancellationRequested();
        page = target;
        hasNext = result.HasNext;
        browse.DataSource = result.Documents.ToList();
        pageLabel.Text = $"Page {page + 1}";
        return result.AtPagingLimit ? "Browse reached its 100,000-document cap. Use another tool for a full export." :
            result.Documents.Count == 0 ? "No documents on this page. Refresh after indexing, or go to the previous page." :
            $"Showing {result.Documents.Count} documents. Paging is not a snapshot; concurrent writes can shift pages.";
    });

    private async Task RunAsync(Func<CancellationToken, Task<string>> action)
    {
        if (operation is not null)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        operation = cancellation;
        UpdateControls();
        status.ForeColor = SystemColors.ControlText;
        status.Text = "Working... Cancel stops waiting but cannot roll back a submitted upload.";
        try
        {
            var message = await action(cancellation.Token);
            if (!IsDisposed)
            {
                status.Text = message;
            }
        }
        catch (Exception error)
        {
            if (!IsDisposed)
            {
                ShowError(error);
            }
        }
        finally
        {
            operation = null;
            if (!IsDisposed)
            {
                UpdateControls();
            }
        }
    }

    private void ShowError(Exception error)
    {
        Trace.TraceWarning("Vector operation failed: {0}", error.GetType().Name);
        status.ForeColor = SystemColors.HotTrack;
        status.Text = SafeErrors.Describe(error);
    }

    private void UpdateControls()
    {
        var idle = operation is null;
        credential.Enabled = idle && options is not null;
        reload.Enabled = idle;
        initialize.Enabled = idle && workspace is not null;
        cancel.Enabled = !idle;
        upload.Enabled = refresh.Enabled = find.Enabled = idle && ready;
        title.ReadOnly = content.ReadOnly = query.ReadOnly = !idle;
        previous.Enabled = idle && ready && page > 0;
        next.Enabled = idle && ready && hasNext;
        upload.Text = pending is null ? "&Add document" : "&Retry same document";
    }
}
