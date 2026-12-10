using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CymaticLabs.InfluxDB.Data;
using CymaticLabs.InfluxDB.Studio.Controls;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    [Trait("Suite", "Unit")]
    public sealed class QueryEditorTests
    {
        [Fact]
        public void Closing_a_selected_tab_before_handle_creation_safely_updates_query_actions()
        {
            ExportTests.OnSta(() =>
            {
                using (var form = new AppForm(false))
                {
                    var tabs = QualificationEnvironment.Field<TabControl>(form, "tabControl");
                    tabs.TabPages.Add(new TabPage("first"));
                    tabs.TabPages.Add(new TabPage("second"));
                    tabs.SelectedIndex = 1;
                    tabs.TabPages[1].Dispose();
                    Assert.False((bool)QualificationEnvironment.Call(form, "CanRunQuery"));
                    form.UpdateUIState();
                }
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Visible_editor_starts_below_headers_after_it_is_added_to_a_tab(bool core)
        {
            ExportTests.OnSta(() =>
            {
                using (var coreSession = new V3CoreSession(new InfluxDbConnection { Generation = InfluxGeneration.V3, Edition = InfluxEdition.V3Core, Endpoint = "http://127.0.0.1:8181", AuthMode = ConnectionAuthMode.Token, Token = "layout-test-only" }))
                using (var form = new Form())
                using (var tabs = new ExtendedTabControl { Dock = DockStyle.Fill })
                {
                    form.Controls.Add(tabs);
                    var editor = new QueryControl { EditorText = "SELECT * FROM temperature" };
                    if (core) editor.Session = coreSession;
                    tabs.AddTabWithControl("query", editor, null);
                    form.Show(); Application.DoEvents();
                    var native = QualificationEnvironment.Field<ScintillaNET.Scintilla>(editor, "queryEditor");
                    Assert.True(native.Lines[0].Height > 0, "Text height: " + native.Lines[0].Height);
                    Assert.True(native.TextWidth(32, editor.EditorText) > 0, "Text width: " + native.TextWidth(32, editor.EditorText));
                    Assert.True(native.Styles[0].Visible);
                    var tools = QualificationEnvironment.Field<ToolStrip>(editor, "queryTools");
                    Assert.True(native.PointToScreen(System.Drawing.Point.Empty).Y >= tools.PointToScreen(new System.Drawing.Point(0, tools.Height)).Y,
                        "The query toolbar covers the first editor line.");
                    var hint = QualificationEnvironment.Field<Label>(editor, "coreLimits");
                    if (core) Assert.True(native.PointToScreen(System.Drawing.Point.Empty).Y >= hint.PointToScreen(new System.Drawing.Point(0, hint.Height)).Y);
                    Assert.True(native.ClientSize.Height > 0);
                    Assert.Equal("SELECT * FROM temperature", native.Text);
                }
            });
        }
        private sealed class SqlSession : IInfluxSession, IQueryService
        {
            public Func<QueryRequest, CancellationToken, Task<QueryResult>> Execute;
            public InfluxDbConnection Connection { get; } = new InfluxDbConnection { Id = "sql", Endpoint = "http://localhost:8181", Generation = InfluxGeneration.V3, Edition = InfluxEdition.V3Core };
            public ServerProfile Profile { get { return Connection.Profile; } }
            public ServerCapabilities Capabilities { get; } = new ServerCapabilities(InfluxCapability.QuerySql);
            public IQueryService Queries { get { return this; } }
            public ICatalogService Catalog { get { throw new NotSupportedException(); } }
            public IReadOnlyCollection<QueryLanguage> SupportedLanguages { get { return new[] { QueryLanguage.Sql }; } }
            public Task<QueryResult> ExecuteAsync(QueryRequest request, CancellationToken cancellation = default(CancellationToken)) { return Execute(request, cancellation); }
            public Task<InfluxDbPingResponse> PingAsync() { throw new NotSupportedException(); }
            public void Dispose() { }
        }

        [Fact]
        public void Editor_uses_the_neutral_contract_without_a_legacy_client()
        {
            ExportTests.OnStaAsync(async () =>
            {
                using (var session = new SqlSession())
                using (var editor = new QueryControl())
                {
                    QueryRequest received = null;
                    session.Execute = async (request, token) =>
                    {
                        received = request;
                        var result = new QueryResult(request); var table = result.StartTable(); table.Name = "sql";
                        await table.AddRowAsync(new[] { QueryValue.From(42L) }, token);
                        table.Complete(new[] { "count" }); result.CommitTable(table); return result;
                    };
                    editor.Session = session; editor.Database = "test"; editor.EditorText = "SELECT 'group by'";
                    Assert.Equal(QueryLanguage.Sql, editor.SelectedLanguage); Assert.Null(editor.InfluxDbClient);
                    Assert.Equal(InfluxCapability.QuerySql, editor.RequiredCapability);
                    await editor.RunQueryAsync(CancellationToken.None);
                    Assert.Equal(QueryLanguage.Sql, received.Language); Assert.Equal("SELECT 'group by'", received.Text);
                    Assert.Equal(1, editor.LastResult.RowCount); Assert.Contains("complete response", editor.ResultsText);
                    var tabs = (TabControl)typeof(QueryControl).GetField("tabControl", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(editor);
                    Assert.StartsWith("Results", tabs.TabPages[0].Text); // Text in a query never defines grouping.
                }
            });
        }

        [Fact]
        public void Cancel_interrupts_the_current_service_call_and_restores_editor_state()
        {
            ExportTests.OnStaAsync(async () =>
            {
                using (var session = new SqlSession())
                using (var editor = new QueryControl())
                {
                    var started = new TaskCompletionSource<bool>();
                    session.Execute = async (request, token) =>
                    { started.SetResult(true); await Task.Delay(Timeout.Infinite, token); throw new InvalidOperationException("Unreachable."); };
                    editor.Session = session; editor.Database = "test"; editor.EditorText = "SELECT * FROM m";
                    var running = editor.RunQueryAsync(CancellationToken.None);
                    await started.Task; Assert.True(editor.IsExecuting);
                    editor.CancelCurrentQuery(); await running;
                    Assert.False(editor.IsExecuting); Assert.Contains("canceled", editor.ResultsText); Assert.Null(editor.LastResult);
                }
            });
        }

        [Fact]
        public void Closing_a_tab_disposes_its_editor_and_result_cache()
        {
            ExportTests.OnSta(() =>
            {
                using (var tabs = new ExtendedTabControl())
                {
                    var result = new QueryResult(new QueryRequest("test", "query"));
                    var editor = new QueryControl(); editor.RenderResult(result);
                    var page = new TabPage("Query"); page.Controls.Add(editor); tabs.TabPages.Add(page);
                    typeof(ExtendedTabControl).GetMethod("CloseTab", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(tabs, new object[] { page });
                    Assert.True(editor.IsDisposed); Assert.False(Directory.Exists(result.CacheDirectory));
                }
            });
        }
    }
}
