using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using CymaticLabs.InfluxDB.Data;

namespace CymaticLabs.InfluxDB.Studio.Dialogs
{
    public sealed class NativeResourcesDialog : Form
    {
        private readonly IInfluxSession session;
        private readonly IBucketAdministration buckets;
        private readonly ICoreAdministration core;
        private readonly ListBox resources = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
        private readonly ListBox children = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
        private readonly List<Button> actions = new List<Button>();
        private readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 45, Padding = new Padding(6) };
        private readonly Button editResource, deleteResource, readChildren, createChild, editChild, deleteChild;
        private bool busy;
        private readonly Func<string, bool> confirmation;
        internal NativeResource SelectedResource { get { return resources.SelectedItem as NativeResource; } }
        internal NativeResource SelectedChild { get { return children.SelectedItem as NativeResource; } }
        public NativeResourcesDialog(IInfluxSession session) : this(session, null) { }
        internal NativeResourcesDialog(IInfluxSession session, Func<string, bool> confirmation)
        {
            this.confirmation = confirmation;
            this.session = session ?? throw new ArgumentNullException("session");
            buckets = session as IBucketAdministration; core = session as ICoreAdministration;
            if (buckets == null && core == null) throw new NotSupportedException("This session has no native resource administration service.");
            var required = buckets != null ? InfluxCapability.ManageBuckets : InfluxCapability.ManageCoreDatabases;
            if (!session.Capabilities.Supports(required)) throw new CapabilityNotSupportedException(required);
            Text = "Native resources — " + session.Profile.Generation + "/" + session.Profile.Edition;
            Size = new Size(1100, 650); MinimumSize = new Size(800, 450); StartPosition = FormStartPosition.CenterParent;
            var identity = new TextBox { Dock = DockStyle.Top, ReadOnly = true, Text = session.Profile.Generation + "/" + session.Profile.Edition + " — " + session.Connection.EndpointUri().AbsoluteUri };
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 250 };
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            Add(top, "Refresh", async () => await LoadResourcesAsync());
            Add(top, buckets != null ? "Create bucket" : "Create database", CreateResourceAsync);
            editResource = Add(top, buckets != null ? "Edit bucket / retention" : "Change database retention", EditResourceAsync);
            deleteResource = Add(top, buckets != null ? "Delete bucket" : "Delete database", DeleteResourceAsync);
            readChildren = Add(bottom, buckets != null ? "Read DBRP mappings" : "Read tables", LoadChildrenAsync);
            createChild = Add(bottom, buckets != null ? "Create DBRP mapping" : "Create table", CreateChildAsync);
            editChild = Add(bottom, buckets != null ? "Edit RP / default" : "Add columns", EditChildAsync);
            deleteChild = Add(bottom, buckets != null ? "Delete DBRP mapping" : "Delete table", DeleteChildAsync);
            split.Panel1.Controls.Add(resources); split.Panel1.Controls.Add(top);
            split.Panel2.Controls.Add(children); split.Panel2.Controls.Add(bottom);
            var hint = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6), Text = buckets != null
                ? "OSS 2.x: retention seconds; 0 = infinite. System / virtual resources are read-only. Profile names are not updated by renaming resources."
                : "Core 3.12: database retention ('none' = infinite); tables and additive columns. Shorter retention can expire data. No token/user management." };
            Controls.Add(split); Controls.Add(status); Controls.Add(hint); Controls.Add(identity);
            resources.SelectedIndexChanged += (sender, args) => { children.Items.Clear(); UpdateActions(); };
            children.SelectedIndexChanged += (sender, args) => UpdateActions();
            FormClosing += (sender, args) => { if (busy) { args.Cancel = true; status.Text = "Wait for the current action to finish; it is not retried automatically."; } };
            Shown += async (sender, args) => await RunAsync(LoadResourcesAsync);
            UpdateActions();
        }
        private Button Add(FlowLayoutPanel panel, string text, Func<Task> action)
        {
            var button = new Button { Text = text, AutoSize = true };
            button.Click += async (sender, args) => await RunAsync(action); panel.Controls.Add(button); actions.Add(button); return button;
        }
        internal void UpdateActions()
        {
            foreach (var button in actions) button.Enabled = !busy;
            resources.Enabled = children.Enabled = !busy;
            bool selected = SelectedResource != null;
            editResource.Enabled = deleteResource.Enabled = !busy && selected && !SelectedResource.IsProtected;
            if (core != null) editResource.Enabled &= session.Capabilities.Supports(InfluxCapability.ChangeCoreRetention);
            var read = buckets != null ? InfluxCapability.ReadDbrp : InfluxCapability.ManageCoreTables;
            var write = buckets != null ? InfluxCapability.ManageDbrp : InfluxCapability.ManageCoreTables;
            readChildren.Enabled = !busy && selected && session.Capabilities.Supports(read);
            createChild.Enabled = !busy && selected && !SelectedResource.IsProtected && session.Capabilities.Supports(write);
            editChild.Enabled = deleteChild.Enabled = !busy && SelectedChild != null && !SelectedChild.IsProtected && session.Capabilities.Supports(write);
            if (core != null) editChild.Enabled &= session.Capabilities.Supports(InfluxCapability.AddCoreColumns);
        }
        private async Task RunAsync(Func<Task> action)
        {
            if (busy) return; busy = true; UpdateActions(); status.Text = "Working…";
            try { await action(); status.Text = "Finished. Resource lists reflect the last successful refresh."; }
            catch (Exception ex) { status.Text = "Action failed or response uncertain. Refresh and verify state before retrying. " + ex.Message; }
            finally { busy = false; UpdateActions(); }
        }
        internal async Task LoadResourcesAsync()
        {
            var rows = buckets != null ? await buckets.ReadBucketsAsync() : await core.ReadDatabasesAsync();
            resources.Items.Clear(); children.Items.Clear(); resources.Items.AddRange(rows.Cast<object>().ToArray());
        }
        internal async Task LoadChildrenAsync()
        {
            var target = SelectedResource; if (target == null) return;
            var rows = buckets != null ? await buckets.ReadDbrpAsync(target) : await core.ReadTablesAsync(target);
            children.Items.Clear(); children.Items.AddRange(rows.Cast<object>().ToArray());
        }
        public static string ConfirmationText(IInfluxSession session, string action, NativeResource target, string changes)
        {
            return action + "\r\n\r\nGeneration / edition: " + session.Profile.Generation + "/" + session.Profile.Edition
                + "\r\nServer: " + session.Connection.EndpointUri().AbsoluteUri
                + "\r\nTarget: " + (target == null ? "New resource in this session" : target.Identity)
                + "\r\n\r\n" + changes;
        }
        private bool Confirm(string action, NativeResource target, string changes)
        {
            var text = ConfirmationText(session, action, target, changes);
            return confirmation != null ? confirmation(text) : MessageBox.Show(this, text, "Confirm native resource action", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;
        }
        private async Task CreateResourceAsync()
        {
            string org = buckets == null ? null : await buckets.GetOrganizationIdAsync();
            var values = Ask(buckets != null ? "Create bucket" : "Create database", new[] { "Name", buckets != null ? "Retention seconds (0 = infinite)" : "Retention (none or e.g. 30d)" }, new[] { "", buckets != null ? "0" : "none" });
            if (values == null) return;
            NativeAdminRequest.Name(values[0]);
            if (buckets != null) Seconds(values[1]);
            else V3CoreSession.ValidateRetention(values[1]);
            if (!Confirm("Create resource", null, "Organization (2.x): " + org + "\r\nName: " + Quote(values[0]) + "\r\nRetention: " + Quote(values[1]))) return;
            if (buckets != null) await buckets.CreateBucketAsync(values[0], Seconds(values[1]));
            else await core.CreateDatabaseAsync(values[0], values[1]);
            await LoadResourcesAsync();
        }
        private async Task EditResourceAsync()
        {
            var target = SelectedResource; if (target == null) return;
            if (core != null)
            {
                var retention = Ask("Change database retention", new[] { "New retention (none or e.g. 30d)" }, new[] { target.Retention ?? "" });
                if (retention == null) return; V3CoreSession.ValidateRetention(retention[0]);
                if (!Confirm("Change database retention", target, "New retention: " + Quote(retention[0]) + "\r\nShorter retention can expire existing points. 'none' removes the retention period.")) return;
                await core.UpdateRetentionAsync(target, retention[0]); await LoadResourcesAsync(); return;
            }
            var values = Ask("Edit bucket", new[] { "Name", "Retention seconds (0 = infinite)" }, new[] { target.Name, target.RetentionSeconds.ToString(CultureInfo.InvariantCulture) });
            if (values == null) return; var seconds = Seconds(values[1]);
            NativeAdminRequest.Name(values[0]);
            if (!Confirm("Change bucket", target, "New name: " + Quote(values[0]) + "\r\nNew retention seconds: " + seconds
                + "\r\nA shorter retention can permanently expire existing points. DBRP mappings may depend on this bucket.")) return;
            await buckets.UpdateBucketAsync(target, values[0], seconds); await LoadResourcesAsync();
        }
        private async Task DeleteResourceAsync()
        {
            var target = SelectedResource; if (target == null) return;
            if (!Confirm("Delete " + target.Kind, target, buckets != null ? "Permanently deletes this bucket and its data. Review dependent DBRP mappings."
                : "Soft-deletes this database and makes all its tables/data unavailable. This UI offers no undo or automatic recreation.")) return;
            if (buckets != null) await buckets.DeleteBucketAsync(target); else await core.DeleteDatabaseAsync(target);
            await LoadResourcesAsync();
        }
        private async Task CreateChildAsync()
        {
            var parent = SelectedResource; if (parent == null) return;
            if (buckets != null)
            {
                var values = Ask("Create DBRP mapping", new[] { "Database alias", "Retention policy", "Default (true/false)" }, new[] { "", "", "false" });
                if (values == null) return; bool useDefault = Boolean(values[2]);
                NativeAdminRequest.Name(values[0]); NativeAdminRequest.Name(values[1]);
                if (!Confirm("Create DBRP mapping", parent, "Database: " + Quote(values[0]) + "\r\nRP: " + Quote(values[1]) + "\r\nDefault: " + useDefault + "\r\nA default mapping changes routing for queries that omit an RP.")) return;
                await buckets.CreateDbrpAsync(parent, values[0], values[1], useDefault);
            }
            else
            {
                var values = Ask("Create table", new[] { "Table name", "Tags (one name per line)", "Fields (one name:type per line; utf8/int64/uint64/float64/bool)" }, new[] { "", "", "value:float64" });
                if (values == null) return; var fields = Fields(values[2]); var tags = Lines(values[1]);
                NativeAdminRequest.Name(values[0]); V3CoreSession.ValidateColumns(tags, fields);
                if (!Confirm("Create table", parent, "Table: " + Quote(values[0]) + "\r\nTags: " + Quote(values[1]) + "\r\nFields: " + Quote(values[2]))) return;
                await core.CreateTableAsync(parent, values[0], tags, fields);
            }
            await LoadChildrenAsync();
        }
        private async Task EditChildAsync()
        {
            var target = SelectedChild; if (target == null) return;
            if (buckets != null)
            {
                var values = Ask("Change DBRP routing", new[] { "Retention policy", "Default (true/false)" }, new[] { target.RetentionPolicy, target.IsDefault ? "true" : "false" });
                if (values == null) return; var useDefault = Boolean(values[1]);
                NativeAdminRequest.Name(values[0]);
                if (!Confirm("Change DBRP mapping", target, "New RP: " + Quote(values[0]) + "\r\nDefault: " + useDefault + "\r\nThis changes query routing. Database and bucket remain bound to the displayed IDs.")) return;
                await buckets.UpdateDbrpAsync(target, values[0], useDefault);
            }
            else
            {
                var values = Ask("Add columns", new[] { "New tags (one name per line)", "New fields (one name:type per line)" }, new[] { "", "" });
                if (values == null) return; var fields = Fields(values[1]); var tags = Lines(values[0]);
                V3CoreSession.ValidateColumns(tags, fields);
                if (!Confirm("Add table columns", target, "Tags: " + Quote(values[0]) + "\r\nFields: " + Quote(values[1]) + "\r\nExisting columns/types are not replaced.")) return;
                await core.AddColumnsAsync(target, tags, fields);
            }
            await LoadChildrenAsync();
        }
        private async Task DeleteChildAsync()
        {
            var target = SelectedChild; if (target == null) return;
            if (!Confirm("Delete " + target.Kind, target, buckets != null ? "Removes this explicit mapping and changes query routing; does not delete bucket data."
                : "Soft-deletes this table and makes its data unavailable. No undo is offered.")) return;
            if (buckets != null) await buckets.DeleteDbrpAsync(target); else await core.DeleteTableAsync(target);
            await LoadChildrenAsync();
        }
        private static string Quote(string value) { return Newtonsoft.Json.JsonConvert.SerializeObject(value); }
        private static long Seconds(string value) { long number; if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number > 31557600000L) throw new ArgumentException("Enter whole retention seconds from 0 to 31557600000."); return number; }
        private static bool Boolean(string value) { bool result; if (!bool.TryParse(value, out result)) throw new ArgumentException("Enter true or false."); return result; }
        private static string[] Lines(string value) { return value.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(v => v.Trim()).Where(v => v.Length > 0).ToArray(); }
        private static IDictionary<string, string> Fields(string value)
        {
            var fields = new Dictionary<string, string>();
            foreach (var line in Lines(value)) { int separator = line.LastIndexOf(':'); if (separator <= 0) throw new ArgumentException("Each field must be name:type."); fields.Add(line.Substring(0, separator), line.Substring(separator + 1)); }
            return fields;
        }
        private string[] Ask(string title, string[] labels, string[] defaults)
        {
            using (var dialog = new Form { Text = title, Size = new Size(660, 430), StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false })
            {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, Padding = new Padding(10) };
                var boxes = new List<TextBox>();
                for (int i = 0; i < labels.Length; i++)
                {
                    layout.Controls.Add(new Label { Text = labels[i], AutoSize = true });
                    var box = new TextBox { Text = defaults[i], Dock = DockStyle.Top, Multiline = labels[i].Contains("line"), Height = labels[i].Contains("line") ? 65 : 24 };
                    boxes.Add(box); layout.Controls.Add(box);
                }
                var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, FlowDirection = FlowDirection.RightToLeft };
                var ok = new Button { Text = "Review…", DialogResult = DialogResult.OK }; var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
                buttons.Controls.Add(ok); buttons.Controls.Add(cancel); dialog.Controls.Add(layout); dialog.Controls.Add(buttons); dialog.AcceptButton = ok; dialog.CancelButton = cancel;
                return dialog.ShowDialog(this) == DialogResult.OK ? boxes.Select(b => b.Text).ToArray() : null;
            }
        }
    }
}
