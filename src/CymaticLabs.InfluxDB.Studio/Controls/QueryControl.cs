using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ScintillaNET;
using CymaticLabs.InfluxDB.Data;

namespace CymaticLabs.InfluxDB.Studio.Controls
{
    public partial class QueryControl : RequestControl
    {
        private readonly ToolStrip queryTools = new ToolStrip { Dock = DockStyle.Top };
        private readonly ToolStripComboBox languages = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
        private readonly NumericUpDown previewLimit = new NumericUpDown { Minimum = 1, Maximum = 10000, Value = 1000, Width = 70 };
        private readonly NumericUpDown timeoutSeconds = new NumericUpDown { Minimum = 1, Maximum = 3600, Value = 30, Width = 55 };
        private readonly NumericUpDown cacheMegabytes = new NumericUpDown { Minimum = 1, Maximum = 1024, Value = 256, Width = 60 };
        private readonly ToolStripButton cancelButton = new ToolStripButton("Cancel") { Enabled = false };
        private readonly ToolStripButton exportResultButton = new ToolStripButton("Export result JSON") { Enabled = false };
        private readonly Label coreLimits = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4),
            Text = "Core: use bounded time ranges; server file/memory limits apply. JSON timestamps without a timezone are displayed as received.", Visible = false };
        private bool updatingLanguages;
        private CancellationTokenSource activeWork;
        private QueryResult lastResult;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string EditorText { get { return queryEditor.Text; } set { queryEditor.Text = value; } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public QueryLanguage SelectedLanguage
        {
            get { return languages.SelectedItem is QueryLanguage ? (QueryLanguage)languages.SelectedItem : QueryLanguage.InfluxQL; }
            set
            {
                if (!languages.Items.Contains(value)) throw new CapabilityNotSupportedException(QueryRequest.Capability(value));
                languages.SelectedItem = value;
            }
        }
        public override InfluxCapability RequiredCapability { get { return languages.Items.Contains(SelectedLanguage) ? QueryRequest.Capability(SelectedLanguage) : InfluxCapability.Unknown; } }
        internal string ResultsText { get { return resultsLabel.Text; } }
        internal QueryResult LastResult { get { return lastResult; } }

        public QueryControl()
        {
            InitializeComponent(); resultsLabel.Text = "";
            languages.ComboBox.FormattingEnabled = true;
            languages.ComboBox.Format += (sender, args) => { if (args.ListItem is QueryLanguage) args.Value = (QueryLanguage)args.ListItem == QueryLanguage.Sql ? "SQL" : args.ListItem.ToString(); };
            queryTools.Items.Add(new ToolStripLabel("Language")); queryTools.Items.Add(languages);
            queryTools.Items.Add(new ToolStripLabel("Preview rows")); queryTools.Items.Add(new ToolStripControlHost(previewLimit));
            queryTools.Items.Add(new ToolStripLabel("Timeout (s)")); queryTools.Items.Add(new ToolStripControlHost(timeoutSeconds));
            queryTools.Items.Add(new ToolStripLabel("Cache (MiB)")); queryTools.Items.Add(new ToolStripControlHost(cacheMegabytes));
            queryTools.Items.Add(cancelButton); queryTools.Items.Add(exportResultButton);
            Controls.Add(coreLimits); coreLimits.BringToFront();
            Controls.Add(queryTools); queryTools.BringToFront();
            // Docking runs in reverse z-order: reserve header space before filling the editor.
            splitContainer1.BringToFront();
            languages.SelectedIndexChanged += (sender, args) =>
            {
                if (updatingLanguages) return;
                queryEditor.LexerName = SelectedLanguage == QueryLanguage.Flux ? "cpp" : "sql";
                NotifyAvailabilityChanged();
            };
            queryEditor.Styles[Style.Sql.Identifier].ForeColor = Color.Blue;
            queryEditor.Styles[Style.Sql.String].ForeColor = Color.Red;
            queryEditor.Styles[Style.Sql.Number].ForeColor = Color.Magenta;
            cancelButton.Click += (sender, args) => CancelCurrentQuery();
            exportResultButton.Click += async (sender, args) => await ExportResultAsync();
            Disposed += (sender, args) => { if (activeWork != null) activeWork.Cancel(); if (lastResult != null) lastResult.Dispose(); };
            UpdateUIState();
        }
        protected override void UpdateUIState()
        {
            coreLimits.Visible = Session is V3CoreSession;
            var previous = SelectedLanguage;
            var available = Session == null || Session.Queries == null ? new QueryLanguage[0]
                : Session.Queries.SupportedLanguages.Where(language => Supports(QueryRequest.Capability(language))).ToArray();
            updatingLanguages = true;
            try
            {
                languages.Items.Clear(); foreach (var language in available) languages.Items.Add(language);
                if (available.Length > 0) languages.SelectedItem = available.Contains(previous) ? previous : available[0];
            }
            finally { updatingLanguages = false; }
            languages.Enabled = !IsExecuting && available.Length > 0;
            cancelButton.Enabled = IsExecuting;
            exportResultButton.Enabled = !IsExecuting && lastResult != null;
        }
        public void CancelCurrentQuery() { if (activeWork != null) activeWork.Cancel(); }
        public override Task ExecuteRequestAsync() { return RunQueryAsync(CancellationToken.None); }
        internal async Task RunQueryAsync(CancellationToken cancellation)
        {
            if (IsExecuting) throw new InvalidOperationException("A query or export is already running.");
            RequireCapability(RequiredCapability);
            var request = new QueryRequest(Database, EditorText, SelectedLanguage, (int)previewLimit.Value,
                TimeSpan.FromSeconds((double)timeoutSeconds.Value), (long)cacheMegabytes.Value * 1024 * 1024);
            var work = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            activeWork = work; IsExecuting = true; UpdateUIState(); NotifyAvailabilityChanged();
            var watch = Stopwatch.StartNew();
            resultsLabel.Text = "Query running…";
            try
            {
                var service = Session.Queries;
                var result = await Task.Run(() => service.ExecuteAsync(request, work.Token));
                if (IsDisposed || work.IsCancellationRequested) { result.Dispose(); work.Token.ThrowIfCancellationRequested(); return; }
                RenderResult(result);
                resultsLabel.Text += "; " + watch.Elapsed.TotalMilliseconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " ms";
            }
            catch (OperationCanceledException) { if (!IsDisposed) resultsLabel.Text = "Query canceled. Previous results, if any, are unchanged."; }
            catch (TimeoutException) { if (!IsDisposed) resultsLabel.Text = "Query timed out. Previous results, if any, are unchanged."; }
            catch
            {
                if (!IsDisposed) resultsLabel.Text = "Query failed. Previous results, if any, are unchanged.";
                throw;
            }
            finally
            {
                activeWork = null; work.Dispose(); IsExecuting = false;
                if (!IsDisposed) { UpdateUIState(); NotifyAvailabilityChanged(); }
            }
        }
        internal void RenderResult(QueryResult result)
        {
            foreach (TabPage page in tabControl.TabPages.Cast<TabPage>().ToArray()) page.Dispose();
            tabControl.TabPages.Clear();
            if (lastResult != null) lastResult.Dispose();
            lastResult = result;
            int index = 0;
            foreach (var table in result.Tables)
            {
                var name = table.Name ?? "statement " + table.StatementId;
                if (name.Length > 120) name = name.Substring(0, 120) + "…";
                var title = (table.Tags.Count > 0 ? "Group " : "Results ") + (++index) + ": " + name;
                var page = new TabPage(title);
                var view = new QueryResultsControl { InfluxDbClient = InfluxDbClient, Database = Database, Dock = DockStyle.Fill };
                view.UpdateResults(table); page.Controls.Add(view); tabControl.TabPages.Add(page);
            }
            resultsLabel.Text = "Preview: " + result.PreviewCount + " / " + result.RowCount + " received rows in " + result.Tables.Count + " tables"
                + (result.PreviewTruncated ? " (truncated; export uses cached rows)" : "")
                + (result.ServerPartial ? "; SERVER PARTIAL — cached rows only" : "; complete response");
            UpdateUIState();
        }
        private async Task ExportResultAsync()
        {
            if (IsExecuting || lastResult == null) return;
            using (var dialog = new SaveFileDialog { Filter = "JSON result with metadata|*.json", FileName = "query_result" + (lastResult.ServerPartial ? "_partial" : "") + ".json" })
            {
                if (dialog.ShowDialog() != DialogResult.OK) return;
                var result = lastResult; var destination = dialog.FileName;
                var work = new CancellationTokenSource(); activeWork = work; IsExecuting = true; UpdateUIState(); NotifyAvailabilityChanged();
                try
                {
                    await Task.Run(() => QueryExporter.WriteFileAsync(destination, (writer, token) =>
                    {
                        QueryExporter.WriteJsonBundle(writer, result, token); return Task.FromResult(0);
                    }, work.Token));
                    if (!IsDisposed) resultsLabel.Text = "Cached result exported. The query was not rerun.";
                }
                catch (OperationCanceledException) { if (!IsDisposed) resultsLabel.Text = "Export canceled. Destination unchanged."; }
                catch (Exception ex) { if (!IsDisposed) AppForm.DisplayException(ex); }
                finally
                {
                    activeWork = null; work.Dispose(); IsExecuting = false;
                    if (!IsDisposed) { UpdateUIState(); NotifyAvailabilityChanged(); }
                }
            }
        }
    }
}
