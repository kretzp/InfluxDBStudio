using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Forms;
using CymaticLabs.InfluxDB.Data;
using CymaticLabs.InfluxDB.Studio.Controls;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    [Trait("Suite", "Unit")]
    public sealed class ExportTests
    {
        [Fact]
        public void Render_and_export_preserve_rows_types_unicode_and_selection()
        {
            OnSta(() =>
            {
                using (var control = new QueryResultsControl())
                {
                    var series = new InfluxDbSeries("temperature", new[] { "time", "value", "active", "note" },
                        new Dictionary<string, string> { { "room", "Küche" } }, new List<IList<object>>
                        {
                            new object[] { "2020-01-01T00:00:00Z", 21.5, true, null },
                            new object[] { "2020-01-01T00:01:00Z", 22.5, false, "warm" }
                        });
                    Assert.Equal(2, control.UpdateResults(series));
                    var list = (ListView)typeof(QueryResultsControl).GetField("listView", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(control);
                    Assert.Equal(5, list.Columns.Count);
                    Assert.Equal("21.5", list.Items[0].SubItems[2].Text);
                    var rows = JArray.Parse(control.CreateJsonExport());
                    var expected = JArray.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(typeof(FixtureServer).Assembly.Location), "Fixtures", "export.json")));
                    Assert.True(JToken.DeepEquals(expected, rows));
                    Assert.Equal(2, rows.Count);
                    Assert.Equal(21.5, (double)rows[0]["value"]);
                    Assert.True((bool)rows[0]["active"]);
                    Assert.Equal(JTokenType.Null, rows[0]["note"].Type);
                    Assert.Empty(JArray.Parse(control.CreateJsonExport(true)));
                    list.CreateControl();
                    list.Items[1].Selected = true;
                    var selected = JArray.Parse(control.CreateJsonExport(true));
                    Assert.Single(selected);
                    Assert.Equal("warm", (string)selected[0]["note"]);
                    using (var writer = new StringWriter(CultureInfo.InvariantCulture))
                    {
                        control.WriteCsvAsync(writer).GetAwaiter().GetResult();
                        Assert.Equal("time,value,active,note\r\n2020-01-01T00:00:00Z,21.5,True,\r\n2020-01-01T00:01:00Z,22.5,False,warm\r\n", writer.ToString());
                    }
                    using (var writer = new StringWriter())
                    {
                        control.WriteCsvAsync(writer, true).GetAwaiter().GetResult();
                        Assert.Equal(2, writer.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries).Length);
                    }
                    control.ClearResults();
                    Assert.Equal(0, list.VirtualListSize);
                    Assert.Equal("[]", control.CreateJsonExport());
                }
            });
        }

        [Fact]
        public void Json_export_preserves_strings_that_need_escaping()
        {
            OnSta(() =>
            {
                using (var control = new QueryResultsControl())
                {
                    const string value = "Küche, \"warm\"\nsecond line";
                    control.UpdateResults(new InfluxDbSeries("m", new[] { "note" }, new Dictionary<string, string>(),
                        new List<IList<object>> { new object[] { value } }));
                    Assert.Equal(value, (string)JArray.Parse(control.CreateJsonExport())[0]["note"]);
                }
            });
        }

        internal static void OnSta(Action action)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
                    action();
                }
                catch (Exception ex) { failure = ex; }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!thread.Join(TimeSpan.FromSeconds(20))) throw new TimeoutException("STA export test timed out.");
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        internal static void OnStaAsync(Func<System.Threading.Tasks.Task> action)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                using (var pump = new Control())
                {
                    pump.CreateControl();
                    pump.BeginInvoke(new Action(async () =>
                    {
                        try { await action(); }
                        catch (Exception ex) { failure = ex; }
                        finally { Application.ExitThread(); }
                    }));
                    Application.Run();
                }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA); thread.Start();
            if (!thread.Join(TimeSpan.FromSeconds(20))) throw new TimeoutException("Async STA test timed out.");
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
