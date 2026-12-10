using System;
using System.Drawing;
using System.Windows.Forms;
using CymaticLabs.InfluxDB.Data;

namespace CymaticLabs.InfluxDB.Studio.Dialogs
{
    public partial class ConnectionDialog : Form
    {
        private readonly ComboBox generation = new ComboBox { Name = "generation", DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly ComboBox edition = new ComboBox { Name = "edition", DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly ComboBox authentication = new ComboBox { Name = "authentication", DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox endpoint = new TextBox { Name = "endpoint" };
        private readonly TextBox organization = new TextBox { Name = "organization" };
        private readonly TextBox organizationId = new TextBox { Name = "organizationId" };
        private readonly TextBox bucket = new TextBox { Name = "bucket" };
        private readonly TextBox bucketId = new TextBox { Name = "bucketId" };
        private readonly TextBox retentionPolicy = new TextBox { Name = "retentionPolicy" };
        private readonly Label profileHint = new Label { AutoSize = true, MaximumSize = new Size(620, 0) };
        private readonly Button detectButton = new Button { Name = "detectButton", Text = "Detect", AutoSize = true };
        private bool binding;
        private string secretReference;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string ConnectionId { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string ConnectionName { get { return name.Text; } set { name.Text = value; } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Host { get { return host.Text; } set { host.Text = value; } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Port { get { return (int)port.Value; } set { port.Value = value == 0 ? 8086 : value; } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Database { get { return database.Text; } set { database.Text = value; } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Username { get { return username.Text; } set { username.Text = value; } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Password { get { return password.Text; } set { password.Text = value; } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool UseSsl { get { return useSsl.Checked; } set { useSsl.Checked = value; } }

        public ConnectionDialog()
        {
            InitializeComponent();
            BuildProfileForm();
            ResetValues();
        }

        private void BuildProfileForm()
        {
            SuspendLayout();
            var table = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, ColumnCount = 2, Padding = new Padding(12) };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Action<string, Control> row = (label, control) =>
            {
                int index = table.RowCount++;
                table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                table.Controls.Add(new Label { Text = label, AutoSize = true, MaximumSize = new Size(155, 0), Margin = new Padding(3, 7, 3, 7) }, 0, index);
                control.Dock = DockStyle.Fill;
                control.Margin = new Padding(3, 4, 3, 4);
                table.Controls.Add(control, 1, index);
            };
            row("Name", name); row("InfluxDB generation", generation); row("Edition", edition);
            row("Server URL", endpoint); row("Authentication", authentication); row("Username", username);
            row("Password / API token", password); row("Database / DBRP alias", database); row("Retention policy (optional)", retentionPolicy);
            row("Organization (2.x)", organization); row("Organization ID (2.x)", organizationId);
            row("Bucket (2.x, optional)", bucket); row("Bucket ID (2.x)", bucketId);
            table.Controls.Add(profileHint, 0, table.RowCount++);
            table.SetColumnSpan(profileHint, 2);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
            foreach (var button in new[] { cancelButon, saveButton, testButton, pingButton, detectButton })
            { button.Anchor = AnchorStyles.None; buttons.Controls.Add(button); }
            detectButton.Click += detectButton_Click;
            password.UseSystemPasswordChar = true;
            Controls.Clear();
            Controls.Add(table); Controls.Add(buttons);
            var legacyInputs = new Panel { Visible = false };
            legacyInputs.Controls.Add(host); legacyInputs.Controls.Add(port); legacyInputs.Controls.Add(useSsl);
            Controls.Add(legacyInputs);
            panel1.Dispose();
            ClientSize = new Size(690, 590);
            MinimumSize = new Size(650, 540);
            generation.Items.AddRange(new object[] { "InfluxDB 1.x", "InfluxDB 2.x", "InfluxDB 3.x" });
            generation.SelectedIndexChanged += (sender, args) =>
            {
                if (binding) return;
                ClearSecret();
                bool previous = binding; binding = true;
                edition.Items.Clear(); edition.Items.Add(generation.SelectedIndex == 0 ? "Legacy 1.x" : generation.SelectedIndex == 1 ? "OSS" : "Core"); edition.SelectedIndex = 0;
                authentication.Items.Clear(); authentication.Items.AddRange(generation.SelectedIndex == 0 ? new object[] { "Anonymous", "Username and password" } : new object[] { "Anonymous", "API token" });
                authentication.SelectedIndex = generation.SelectedIndex == 0 ? 0 : 1;
                if (endpoint.Text == "http://localhost:8086" && generation.SelectedIndex == 2) endpoint.Text = "http://localhost:8181";
                else if (endpoint.Text == "http://localhost:8181" && generation.SelectedIndex != 2) endpoint.Text = "http://localhost:8086";
                binding = previous;
                UpdateProfileFields();
            };
            authentication.SelectedIndexChanged += (sender, args) => { if (!binding) { ClearSecret(); UpdateProfileFields(); } };
            foreach (var input in new[] { endpoint, username, organization, organizationId })
                input.TextChanged += (sender, args) => { if (!binding) ClearSecret(); };
            password.TextChanged += (sender, args) => { if (!binding) secretReference = null; };
            FormClosing += (sender, args) =>
            {
                if (DialogResult != DialogResult.OK) return;
                try { CreateConnection(); }
                catch (ArgumentException) { args.Cancel = true; MessageBox.Show("Enter a name and a valid server profile/URL.", "Invalid Connection", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            };
            ResumeLayout(true);
        }

        private void ClearSecret() { password.Clear(); secretReference = null; }
        private void UpdateProfileFields()
        {
            bool v1 = generation.SelectedIndex == 0;
            bool v2 = generation.SelectedIndex == 1;
            username.Enabled = v1 && authentication.SelectedIndex == 1;
            password.Enabled = authentication.SelectedIndex == 1;
            database.Enabled = true;
            retentionPolicy.Enabled = v1 || v2;
            organization.Enabled = organizationId.Enabled = bucket.Enabled = bucketId.Enabled = v2;
            testButton.Enabled = pingButton.Enabled = true;
            profileHint.Text = v1 ? "Use the full server URL, including any reverse-proxy base path. Enter missing credentials again."
                : v2 ? "OSS 2.x: token and organization required. Set a bucket to bypass discovery. InfluxQL needs DB/RP and a token belonging to this organization. Schema: last 30 days."
                : "3 Core: token and database; no organization or bucket. SQL and InfluxQL only. Core query-file limits apply; use bounded time ranges. Schema shows all columns, tag keys and tag values.";
        }

        private async void testButton_Click(object sender, EventArgs e)
        {
            try
            {
                using (var session = InfluxDbClientFactory.CreateSession(CreateConnection()))
                {
                    await session.PingAsync();
                    if (session.Connection.Generation == InfluxGeneration.V2 && !string.IsNullOrWhiteSpace(session.Connection.Bucket))
                        await session.Catalog.ListChildrenAsync(new CatalogResource(session.Connection.Bucket, CatalogResourceKind.Bucket));
                    else if (session.Connection.Generation != InfluxGeneration.V2 && !string.IsNullOrWhiteSpace(session.Connection.Database))
                        await session.Catalog.ListChildrenAsync(new CatalogResource(session.Connection.Database, CatalogResourceKind.Database));
                    else await session.Catalog.ListResourcesAsync();
                    MessageBox.Show("Connection successful.", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception) { MessageBox.Show("Connection check failed. Verify the URL, profile and credentials.", "Connection Failed", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private async void pingButton_Click(object sender, EventArgs e)
        {
            try
            {
                using (var session = InfluxDbClientFactory.CreateSession(CreateConnection()))
                {
                    var result = await session.PingAsync();
                    var version = System.Text.RegularExpressions.Regex.Match(result.Version, "^[0-9]+\\.[0-9]+(?:\\.[0-9]+)?$");
                    MessageBox.Show(string.Format("Response time: {0:0} ms\nReported version: {1}", result.ResponseTime.TotalMilliseconds,
                        version.Success ? version.Value : "unknown"), "Ping", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception) { MessageBox.Show("Ping failed. Verify the URL, profile and credentials.", "Ping", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private async void detectButton_Click(object sender, EventArgs e)
        {
            try { MessageBox.Show(await ProfileProbe.ProbeAsync(CreateConnection()), "Server Detection", MessageBoxButtons.OK, MessageBoxIcon.Information); }
            catch (Exception) { MessageBox.Show("Detection failed. Verify the URL and TLS certificate; choose the profile manually.", "Server Detection", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        public void ResetValues()
        {
            binding = true;
            ConnectionId = Guid.NewGuid().ToString("N"); ConnectionName = "New Connection";
            Host = "localhost"; Port = 8086; UseSsl = false;
            generation.SelectedIndex = 0;
            edition.Items.Clear(); edition.Items.Add("Legacy 1.x"); edition.SelectedIndex = 0;
            authentication.Items.Clear(); authentication.Items.AddRange(new object[] { "Anonymous", "Username and password" }); authentication.SelectedIndex = 0;
            endpoint.Text = "http://localhost:8086";
            Database = Username = organization.Text = organizationId.Text = bucket.Text = bucketId.Text = retentionPolicy.Text = "";
            ClearSecret(); binding = false; UpdateProfileFields();
        }

        public void BindToConnection(InfluxDbConnection connection)
        {
            if (connection == null) throw new ArgumentNullException("connection");
            connection.Validate();
            ResetValues(); binding = true;
            ConnectionId = connection.Id; ConnectionName = connection.Name;
            generation.SelectedIndex = (int)connection.Generation - 1;
            edition.Items.Clear(); edition.Items.Add(connection.Generation == InfluxGeneration.V1 ? "Legacy 1.x" : connection.Generation == InfluxGeneration.V2 ? "OSS" : "Core"); edition.SelectedIndex = 0;
            authentication.Items.Clear(); authentication.Items.AddRange(connection.Generation == InfluxGeneration.V1 ? new object[] { "Anonymous", "Username and password" } : new object[] { "Anonymous", "API token" });
            authentication.SelectedIndex = connection.AuthMode == ConnectionAuthMode.Anonymous ? 0 : 1;
            endpoint.Text = connection.HttpConnectionString;
            Host = connection.Host; Port = connection.Port; UseSsl = connection.UseSsl;
            Database = connection.Database; Username = connection.Username;
            organization.Text = connection.Organization; organizationId.Text = connection.OrganizationId;
            bucket.Text = connection.Bucket; bucketId.Text = connection.BucketId; retentionPolicy.Text = connection.RetentionPolicy;
            Password = connection.AuthMode == ConnectionAuthMode.Token ? connection.Token : connection.Password;
            secretReference = connection.SecretReference;
            binding = false; UpdateProfileFields();
        }

        public InfluxDbConnection CreateConnection()
        {
            if (string.IsNullOrWhiteSpace(ConnectionName)) throw new ArgumentException("Enter a connection name.");
            var c = new InfluxDbConnection
            {
                Id = ConnectionId ?? Guid.NewGuid().ToString("N"), Name = ConnectionName,
                Generation = (InfluxGeneration)(generation.SelectedIndex + 1),
                Edition = generation.SelectedIndex == 0 ? InfluxEdition.LegacyV1 : generation.SelectedIndex == 1 ? InfluxEdition.OssV2 : InfluxEdition.V3Core,
                Endpoint = endpoint.Text.Trim(), AuthMode = authentication.SelectedIndex == 0 ? ConnectionAuthMode.Anonymous : generation.SelectedIndex == 0 ? ConnectionAuthMode.Basic : ConnectionAuthMode.Token,
                Username = generation.SelectedIndex == 0 ? Username : null,
                Database = Database, RetentionPolicy = retentionPolicy.Text,
                Organization = generation.SelectedIndex == 1 ? organization.Text : null, OrganizationId = generation.SelectedIndex == 1 ? organizationId.Text : null,
                Bucket = generation.SelectedIndex == 1 ? bucket.Text : null, BucketId = generation.SelectedIndex == 1 ? bucketId.Text : null, SecretReference = secretReference
            };
            c.Validate();
            var uri = c.EndpointUri(); c.Host = uri.Host; c.Port = (ushort)uri.Port; c.UseSsl = uri.Scheme == "https";
            if (c.AuthMode == ConnectionAuthMode.Basic) c.Password = Password;
            else if (c.AuthMode == ConnectionAuthMode.Token) c.Token = Password;
            return c;
        }

        public void UpdateConnectionFromDialog(InfluxDbConnection connection)
        {
            if (connection == null) throw new ArgumentNullException("connection");
            var candidate = CreateConnection();
            Newtonsoft.Json.JsonConvert.PopulateObject(Newtonsoft.Json.JsonConvert.SerializeObject(candidate), connection);
            connection.Password = candidate.Password; connection.Token = candidate.Token;
        }
    }
}
