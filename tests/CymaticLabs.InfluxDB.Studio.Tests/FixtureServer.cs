using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using CymaticLabs.InfluxDB.Data;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    // Real loopback HTTP, exercising the unchanged application adapter and its client library.
    internal sealed class FixtureServer : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly Task worker;
        private readonly string body;
        private readonly int status;
        private readonly string version;
        private readonly int headerDelay;
        private readonly int bodyDelay;
        private readonly System.Threading.CancellationTokenSource shutdown = new System.Threading.CancellationTokenSource();
        public readonly List<string> Requests = new List<string>();
        public ushort Port { get; private set; }

        public FixtureServer(string fixture, int status = 200, string version = "1.8.10", int headerDelay = 0, int bodyDelay = 0, string bodyOverride = null)
        {
            this.body = bodyOverride ?? (fixture == null ? "" : File.ReadAllText(Path.Combine(Path.GetDirectoryName(typeof(FixtureServer).Assembly.Location), "Fixtures", fixture)));
            this.status = status;
            this.version = version;
            this.headerDelay = headerDelay; this.bodyDelay = bodyDelay;
            listener.Start();
            Port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            worker = Task.Run(Serve); // Never capture the WinForms test's synchronization context.
        }

        public InfluxDbClient Client(string username = "fixture-user", string password = "fixture-password")
        {
            return InfluxDbClientFactory.Create(new InfluxDbConnection("fixture", "Fixture", "127.0.0.1", Port, username, password, false));
        }

        private async Task Serve()
        {
            try
            {
                while (true)
                {
                    using (var socket = await listener.AcceptTcpClientAsync())
                    using (var stream = socket.GetStream())
                    {
                        socket.ReceiveTimeout = 5000;
                        var header = new StringBuilder();
                        while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                        {
                            int next = stream.ReadByte();
                            if (next < 0) throw new IOException("Incomplete fixture request.");
                            header.Append((char)next);
                            if (header.Length > 65536) throw new IOException("Fixture request too large.");
                        }
                        if (header.ToString().IndexOf("Expect: 100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            byte[] interim = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                            await stream.WriteAsync(interim, 0, interim.Length);
                        }
                        int length = 0;
                        foreach (var line in header.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None))
                            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(line.Substring(15).Trim());
                        if (length > 1048576) throw new IOException("Fixture body too large.");
                        var content = new byte[length];
                        for (int read = 0; read < length;)
                        {
                            int count = await stream.ReadAsync(content, read, length - read);
                            if (count == 0) throw new IOException("Incomplete fixture body.");
                            read += count;
                        }
                        lock (Requests) Requests.Add(header + Encoding.UTF8.GetString(content));
                        var payload = Encoding.UTF8.GetBytes(body);
                        var response = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + " Fixture\r\nContent-Type: application/json\r\nX-Influxdb-Version: " + version + "\r\nContent-Length: " + payload.Length + "\r\nConnection: close\r\n\r\n");
                        if (headerDelay > 0) await Task.Delay(headerDelay, shutdown.Token);
                        await stream.WriteAsync(response, 0, response.Length);
                        if (bodyDelay > 0) await Task.Delay(bodyDelay, shutdown.Token);
                        await stream.WriteAsync(payload, 0, payload.Length);
                    }
                }
            }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            catch (IOException) { } // Expected when a cancellation test closes its client connection.
            catch (OperationCanceledException) { }
            catch (InvalidOperationException) when (shutdown.IsCancellationRequested) { } // Stop can race with the next Accept.
        }

        public string Request()
        {
            lock (Requests) return string.Join("\n", Requests);
        }

        public void Dispose()
        {
            shutdown.Cancel();
            listener.Stop();
            if (!worker.Wait(TimeSpan.FromSeconds(6))) throw new TimeoutException("Fixture server did not stop.");
            shutdown.Dispose();
        }
    }
}
