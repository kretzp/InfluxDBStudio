using System;
using System.Reflection;
using System.Windows.Forms;
using CymaticLabs.InfluxDB.Data;
using CymaticLabs.InfluxDB.Studio.Controls;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    [Trait("Suite", "Unit")]
    public sealed class CapabilityUiTests
    {
        private static T Field<T>(object instance, string name)
        {
            return (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(instance);
        }

        [Fact]
        public void Main_toolbar_and_all_contexts_follow_profile_and_selection_changes()
        {
            ExportTests.OnSta(() =>
            {
                using (var server = new FixtureServer("success.json"))
                using (var blocked = SessionTests.Restricted(server))
                using (var full = (V1Session)server.Client())
                using (var form = new AppForm(false)) // No real settings, dialogs, or application startup.
                {
                    var tree = Field<TreeView>(form, "connectionsTreeView");
                    var root = new TreeNode("Fixture", 1, 1) { Tag = blocked.Connection };
                    var database = new TreeNode("studio_fixture", 2, 2);
                    var measurement = new TreeNode("temperature", 3, 3);
                    root.Nodes.Add(database);
                    database.Nodes.Add(measurement);
                    tree.Nodes.Add(root);
                    AppForm.ActiveClients.Add(blocked);
                    var connectionActions = new[] { "showUsersButton", "showUsersToolStripMenuItem", "showPoliciesButton", "showPoliciesToolStripMenuItem",
                        "showStatsButton", "showStatisticsToolStripMenuItem", "showDiagnosticsButton", "diagnosticsToolStripMenuItem",
                        "createDatabaseButton", "createDatabaseToolStripMenuItem", "showQueriesButton", "showQueriesContextMenuItem", "showQueriesToolStripMenuItem" };
                    var databaseActions = new[] { "newQueryButton", "newQueryToolStripMenuItem2", "newQueryToolStripMenuItem", "continuousQueryButton",
                        "continousQueriesToolStripMenuItem", "backFillButton", "backFillToolStripMenuItem", "dropDatabaseButton", "dropDatabaseToolStripMenuItem" };
                    var measurementActions = new[] { "newQueryButton", "newQueryToolStripMenuItem1", "tagKeysButton", "tagKeysToolStripMenuItem",
                        "tagValuesButton", "tagValuesToolStripMenuItem", "fieldKeysButton", "fieldKeysToolStripMenuItem", "showSeriesButton",
                        "showSeriesToolStripMenuItem", "dropSeriesButton", "dropSeriesToolStripMenuItem", "dropMeasurementButton", "dropMeasurementToolStripMenuItem" };
                    var nodes = new[] { root, database, measurement };
                    var actions = new[] { connectionActions, databaseActions, measurementActions };
                    for (int i = 0; i < nodes.Length; i++)
                    {
                        tree.SelectedNode = nodes[i];
                        form.UpdateUIState();
                        foreach (var name in actions[i]) Assert.False(Field<ToolStripItem>(form, name).Enabled, name);
                        Assert.Throws<CapabilityNotSupportedException>(() => form.RequireNodeCapability(nodes[i], InfluxCapability.QueryInfluxQL));
                    }
                    // Re-evaluate from selection/profile, not from stale disabled state.
                    AppForm.ActiveClients.Clear();
                    AppForm.ActiveClients.Add(full);
                    root.Tag = full.Connection;
                    for (int i = 0; i < nodes.Length; i++)
                    {
                        tree.SelectedNode = nodes[i];
                        form.UpdateUIState();
                        foreach (var name in actions[i]) Assert.True(Field<ToolStripItem>(form, name).Enabled, name);
                    }
                    tree.SelectedNode = database;
                    database.Text = "_internal";
                    form.UpdateUIState();
                    Assert.False(Field<ToolStripItem>(form, "dropDatabaseButton").Enabled);
                    Assert.Empty(server.Requests);
                    AppForm.ActiveClients.Clear();
                }
            });
        }

        [Fact]
        public void Run_query_uses_the_active_tabs_profile_not_the_tree_selection()
        {
            ExportTests.OnSta(() =>
            {
                using (var server = new FixtureServer("success.json"))
                using (var blocked = SessionTests.Restricted(server))
                using (var querySession = SessionTests.Restricted(server, InfluxCapability.QueryInfluxQL))
                using (var form = new AppForm(false))
                using (var query = new QueryControl())
                {
                    var tabs = Field<TabControl>(form, "tabControl");
                    var page = new TabPage("Query");
                    page.Controls.Add(query);
                    tabs.TabPages.Add(page);
                    tabs.SelectedTab = page;
                    query.InfluxDbClient = blocked;
                    form.UpdateUIState();
                    Assert.False(Field<ToolStripItem>(form, "runQueryButton").Enabled);
                    query.InfluxDbClient = querySession;
                    form.UpdateUIState();
                    Assert.True(Field<ToolStripItem>(form, "runQueryButton").Enabled);
                    Assert.True(Field<ToolStripItem>(form, "runQueryToolStripMenuItem").Enabled);
                    Assert.Empty(server.Requests);
                }
            });
        }

        [Fact]
        public void Embedded_admin_actions_are_disabled_even_when_rows_are_selected()
        {
            ExportTests.OnSta(() =>
            {
                using (var server = new FixtureServer("success.json"))
                using (var readOnly = SessionTests.Restricted(server, InfluxCapability.ReadUsers, InfluxCapability.ReadRetentionPolicies,
                    InfluxCapability.ReadRunningQueries, InfluxCapability.ReadContinuousQueries))
                using (var users = new InfluxDbUsersControl())
                using (var policies = new RetentionPolicyControl())
                using (var queries = new RunningQueriesControl())
                using (var cqs = new ContinuousQueryControl())
                {
                    users.InfluxDbClient = readOnly;
                    policies.InfluxDbClient = readOnly;
                    queries.InfluxDbClient = readOnly;
                    cqs.InfluxDbClient = readOnly;
                    var usersList = Field<ListView>(users, "usersListView");
                    usersList.CreateControl();
                    usersList.Items.Add(new ListViewItem("reader") { Tag = new InfluxDbUser("reader", false) }).Selected = true;
                    var policiesList = Field<ListView>(policies, "listView");
                    policiesList.CreateControl();
                    policiesList.Items.Add(new ListViewItem("a") { Tag = new InfluxDbRetentionPolicy { Name = "a" } });
                    policiesList.Items.Add(new ListViewItem("b") { Tag = new InfluxDbRetentionPolicy { Name = "b" } }).Selected = true;
                    foreach (var name in new[] { "createUserButton", "createUserToolStripMenuItem", "editUserButton", "dropUserButton", "changePasswordButton", "grantPrivilegeButton", "editPrivilegeButton" })
                        Assert.False(Field<ToolStripItem>(users, name).Enabled);
                    foreach (var name in new[] { "createButton", "createPolicyToolStripMenuItem", "alterButton", "dropButton" })
                        Assert.False(Field<ToolStripItem>(policies, name).Enabled);
                    var list = Field<ListView>(queries, "listView");
                    list.CreateControl();
                    list.Items.Add(new ListViewItem("42") { Tag = new InfluxDbRunningQuery(42, "studio_fixture", "1s", "SELECT * FROM m") }).Selected = true;
                    Assert.False(Field<ToolStripItem>(queries, "killQueryButton").Enabled);
                    Assert.False(Field<ToolStripItem>(queries, "killQueryToolStripMenuItem").Enabled);
                    Assert.False(Field<ToolStripItem>(cqs, "createCqButton").Enabled);
                    Assert.False(Field<ToolStripItem>(cqs, "createCQToolStripMenuItem").Enabled);
                    Assert.False(Field<ToolStripItem>(cqs, "backFillButton").Enabled);
                    Assert.Empty(server.Requests);
                }
            });
        }
    }
}
