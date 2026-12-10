using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CymaticLabs.InfluxDB.Data;

namespace CymaticLabs.InfluxDB.Studio.Controls
{
    public partial class QueryResultsControl : UserControl
    {
        private QueryTable table;
        private QueryResult ownedResult;
        private CancellationTokenSource exportWork;
        private readonly Label previewLabel = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(3) };
        private readonly ToolStripMenuItem cancelExport = new ToolStripMenuItem("Cancel export") { Enabled = false };
        private const int DisplayColumns = 64;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public InfluxDbClient InfluxDbClient { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Database { get; set; }
        internal string PreviewText { get { return previewLabel.Text; } }

        public QueryResultsControl()
        {
            InitializeComponent();
            Controls.Add(previewLabel);
            previewLabel.BringToFront();
            listView.VirtualMode = true;
            listView.RetrieveVirtualItem += (sender, args) => args.Item = RenderRow(args.ItemIndex);
            var withTags = new ToolStripMenuItem("CSV with group tags");
            withTags.Click += async (sender, args) => await ExportAsync(false, true, true);
            exportAllToolStripMenuItem.DropDownItems.Add(withTags);
            contextMenuStrip.Items.Add(cancelExport);
            cancelExport.Click += (sender, args) => { if (exportWork != null) exportWork.Cancel(); };
            Disposed += (sender, args) => { if (exportWork != null) exportWork.Cancel(); if (ownedResult != null) ownedResult.Dispose(); };
        }

        private ListViewItem RenderRow(int index)
        {
            if (table == null || index < 0 || index >= table.PreviewRows.Count) return new ListViewItem("");
            var row = table.PreviewRows[index];
            var item = new ListViewItem((index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (var value in row.Take(DisplayColumns))
            {
                var text = value.Format();
                if (value.Kind == QueryValueKind.Timestamp && AppForm.Settings != null)
                    text = ((QueryTimestamp)value.Value).FormatDisplay(AppForm.Settings.DateFormat, AppForm.Settings.TimeFormat);
                if (text.Length > 4096) text = text.Substring(0, 4096) + "…";
                item.SubItems.Add(text);
            }
            return item;
        }
        public void ClearResults()
        {
            if (exportWork != null) exportWork.Cancel();
            listView.VirtualListSize = 0;
            listView.Columns.Clear(); tagsTextBox.Text = ""; previewLabel.Text = ""; table = null;
            if (ownedResult != null) { ownedResult.Dispose(); ownedResult = null; }
        }
        public int UpdateResults(InfluxDbSeries result, bool clear = false)
        {
            ClearResults();
            ownedResult = QueryResult.FromLegacy(result);
            return UpdateResults(ownedResult.Tables[0]);
        }
        public int UpdateResults(QueryTable result)
        {
            if (result == null) throw new ArgumentNullException("result");
            if (ownedResult != null && !ownedResult.Tables.Contains(result)) { ownedResult.Dispose(); ownedResult = null; }
            table = result;
            listView.BeginUpdate();
            try
            {
                listView.VirtualListSize = 0; listView.Columns.Clear();
                listView.Columns.Add("#", 64);
                foreach (var column in table.Columns.Take(DisplayColumns)) listView.Columns.Add(column.ExportName.Length > 256 ? column.ExportName.Substring(0, 256) + "…" : column.ExportName, 140);
                tagsTextBox.Text = string.Join(", ", table.Tags.Select(tag => tag.Key + " = " + tag.Value));
                if (tagsTextBox.Text.Length > 4096) tagsTextBox.Text = tagsTextBox.Text.Substring(0, 4096) + "…";
                splitContainer.Panel1Collapsed = table.Tags.Count == 0;
                listView.VirtualListSize = table.PreviewRows.Count;
                previewLabel.Text = "Preview: " + table.PreviewRows.Count + " / " + table.RowCount + " received rows"
                    + (table.PreviewTruncated ? " (truncated; export includes cached rows)" : "")
                    + (table.Columns.Count > DisplayColumns ? "; only first 64 columns displayed" : "")
                    + (table.ServerPartial ? "; SERVER PARTIAL — cached rows only" : "");
            }
            finally { listView.EndUpdate(); }
            return table.PreviewRows.Count;
        }
        private IReadOnlyList<IReadOnlyList<QueryValue>> SelectedRows()
        {
            return listView.SelectedIndices.Cast<int>().Where(index => index >= 0 && index < table.PreviewRows.Count)
                .Select(index => table.PreviewRows[index]).ToArray();
        }
        internal Task WriteCsvAsync(TextWriter writer, bool onlySelected = false)
        {
            if (table == null) return Task.FromResult(0);
            return QueryExporter.WriteCsvAsync(writer, table, onlySelected ? SelectedRows() : table.ReadRows());
        }
        internal string CreateJsonExport(bool onlySelected = false)
        {
            if (table == null) return "[]";
            using (var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture))
            {
                QueryExporter.WriteJsonRows(writer, table, onlySelected ? SelectedRows() : table.ReadRows());
                return writer.ToString();
            }
        }
        private async Task ExportAsync(bool selected, bool csv, bool includeTags = false)
        {
            if (table == null || exportWork != null) return;
            var current = table;
            // Take UI selection on the STA thread before moving any work to a worker thread.
            var selectedRows = selected ? SelectedRows() : null;
            saveFileDialog.FileName = "query_rows" + (current.ServerPartial ? "_partial" : "") + (csv ? ".csv" : ".json");
            saveFileDialog.Filter = csv ? "CSV files|*.csv|All files|*.*" : "JSON files|*.json|All files|*.*";
            if (saveFileDialog.ShowDialog() != DialogResult.OK) return;
            var destination = saveFileDialog.FileName;
            var work = new CancellationTokenSource(); exportWork = work;
            exportAllToolStripMenuItem.Enabled = exportSelectedToolStripMenuItem.Enabled = false; cancelExport.Enabled = true;
            try
            {
                await Task.Run(() => QueryExporter.WriteFileAsync(destination, async (writer, token) =>
                {
                    var rows = selected ? selectedRows : current.ReadRows(token);
                    if (csv) await QueryExporter.WriteCsvAsync(writer, current, rows, includeTags, token).ConfigureAwait(false);
                    else QueryExporter.WriteJsonRows(writer, current, rows, token);
                }, work.Token));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!IsDisposed) AppForm.DisplayException(ex); }
            finally
            {
                if (!IsDisposed) { exportAllToolStripMenuItem.Enabled = exportSelectedToolStripMenuItem.Enabled = true; cancelExport.Enabled = false; }
                exportWork = null; work.Dispose();
            }
        }
        private async void exportAllCsvToolStripMenuItem_Click(object sender, EventArgs e) { await ExportAsync(false, true); }
        private async void exportSelectedCsvToolStripMenuItem_Click(object sender, EventArgs e) { await ExportAsync(true, true); }
        private async void jSONToolStripMenuItem_Click(object sender, EventArgs e) { await ExportAsync(false, false); }
        private async void jSONToolStripMenuItem1_Click(object sender, EventArgs e) { await ExportAsync(true, false); }
    }
}
