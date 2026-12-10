using System;
using System.Net;
using System.Threading.Tasks;

namespace CymaticLabs.InfluxDB.Data
{
    internal static class ProfileProbe
    {
        // A hint only: never changes the selected profile and never sends credentials.
        internal static async Task<string> ProbeAsync(InfluxDbConnection connection)
        {
            connection.Validate();
            using (var http = ConnectionTransport.Create(new ConnectionTlsPolicy(), connection.EndpointUri()))
            {
                http.Timeout = TimeSpan.FromSeconds(10);
                using (var response = await http.GetAsync(new Uri(connection.EndpointUri(), "ping"), System.Net.Http.HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                        return "The server responds but requires permission. The version could not be determined.";
                    if (!response.IsSuccessStatusCode) return "The endpoint did not return a successful ping. Verify the selected profile and URL.";
                    System.Collections.Generic.IEnumerable<string> versions;
                    if (!response.Headers.TryGetValues("X-Influxdb-Version", out versions)) return "The server responds, but the version is unknown. Keep or choose the profile manually.";
                    var version = System.Linq.Enumerable.FirstOrDefault(versions) ?? "";
                    var match = System.Text.RegularExpressions.Regex.Match(version, "^[123]\\.[0-9]+(?:\\.[0-9]+)?$");
                    if (!match.Success) return "The server responds, but the version is unknown. Choose the profile manually.";
                    return "Reported InfluxDB version: " + match.Value + ". The selected profile was not changed.";
                }
            }
        }
    }
}
