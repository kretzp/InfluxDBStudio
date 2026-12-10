using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using CymaticLabs.InfluxDB.Data;
using Xunit;

namespace CymaticLabs.InfluxDB.Studio.Tests
{
    [Trait("Suite", "Unit")]
    public sealed class TlsTests
    {
        [Theory]
        [InlineData(SslPolicyErrors.None, true)]
        [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch, false)]
        [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, false)]
        [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors, false)]
        [InlineData(SslPolicyErrors.RemoteCertificateNotAvailable, false)]
        public void Strict_policy_rejects_all_certificate_errors(SslPolicyErrors errors, bool expected)
        {
            using (var certificate = Certificate())
                Assert.Equal(expected, new ConnectionTlsPolicy().Validate(certificate, errors));
        }

        [Fact]
        public void A_missing_certificate_is_always_rejected()
        {
            var policy = new ConnectionTlsPolicy { AllowUntrustedCertificates = true };
            Assert.False(policy.Validate(null, SslPolicyErrors.None));
            Assert.False(policy.Validate(null, SslPolicyErrors.RemoteCertificateNotAvailable));
            using (var certificate = Certificate())
                Assert.False(policy.Validate(certificate, SslPolicyErrors.RemoteCertificateNotAvailable));
        }

        // Deliberately touch the obsolete global callback to verify transport isolation.
#pragma warning disable SYSLIB0014
        [Fact]
        public async Task Untrusted_v1_connection_does_not_weaken_other_sessions_or_shared_transport()
        {
            var originalCallback = ServicePointManager.ServerCertificateValidationCallback;
            var originalDefault = V1TlsDefaults.AllowUntrusted;
            RemoteCertificateValidationCallback unrelatedCallback = (sender, certificate, chain, errors) => true;
            try
            {
                // Even an unrelated process callback must not bypass our strict per-handler validation.
                ServicePointManager.ServerCertificateValidationCallback = unrelatedCallback;
                using (var server = new TlsServer())
                {
                    var connection = new InfluxDbConnection("tls", "TLS fixture", "127.0.0.1", server.Port, "", "", true);
                    V1TlsDefaults.AllowUntrusted = true;
                    using (var untrusted = InfluxDbClientFactory.CreateSession(connection))
                    {
                        V1TlsDefaults.AllowUntrusted = false;
                        using (var strict = InfluxDbClientFactory.CreateSession(connection))
                        using (var futureTransport = ConnectionTransport.Create(new ConnectionTlsPolicy()))
                        {
                            futureTransport.Timeout = TimeSpan.FromSeconds(10);
                            // The self-signed fixture is untrusted and names localhost, not 127.0.0.1.
                            var allowed = untrusted.PingAsync();
                            var denied = Assert.ThrowsAsync<HttpRequestException>(() => strict.PingAsync());
                            var futureDenied = Assert.ThrowsAsync<HttpRequestException>(() => futureTransport.GetAsync(connection.HttpConnectionString + "/ping"));
                            await Task.WhenAll(allowed, denied, futureDenied);
                            Assert.True((await allowed).Success);
                            Assert.Same(unrelatedCallback, ServicePointManager.ServerCertificateValidationCallback);
                            Assert.True(((V1Session)untrusted).TlsPolicy.AllowUntrustedCertificates);
                            Assert.False(((V1Session)strict).TlsPolicy.AllowUntrustedCertificates);
                        }
                    }
                }
            }
            finally
            {
                V1TlsDefaults.AllowUntrusted = originalDefault;
                ServicePointManager.ServerCertificateValidationCallback = originalCallback;
            }
        }

#pragma warning restore SYSLIB0014

        private static X509Certificate2 Certificate()
        {
            // Public test fixture key only; never installed in any certificate store.
            return X509CertificateLoader.LoadPkcs12FromFile(Path.Combine(Path.GetDirectoryName(typeof(FixtureServer).Assembly.Location), "Fixtures", "tls-test-only.pfx"), "", X509KeyStorageFlags.UserKeySet);
        }

        private sealed class TlsServer : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly X509Certificate2 certificate = Certificate();
            private readonly Task worker;
            public ushort Port { get; private set; }

            public TlsServer()
            {
                listener.Start();
                Port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
                worker = Serve();
            }

            private async Task Serve()
            {
                try
                {
                    while (true)
                    {
                        using (var socket = await listener.AcceptTcpClientAsync())
                        using (var ssl = new SslStream(socket.GetStream(), false))
                        {
                            try
                            {
                                socket.ReceiveTimeout = 5000;
                                await ssl.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
                                var header = new StringBuilder();
                                while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                                {
                                    int next = ssl.ReadByte();
                                    if (next < 0) break;
                                    header.Append((char)next);
                                    if (header.Length > 16384) throw new IOException("TLS fixture request too large.");
                                }
                                if (header.Length == 0) continue;
                                var bytes = Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nX-Influxdb-Version: 1.8.10\r\nConnection: close\r\n\r\n");
                                await ssl.WriteAsync(bytes, 0, bytes.Length);
                            }
                            catch (IOException) { } // Expected when a strict client rejects this test certificate.
                            catch (AuthenticationException) { }
                        }
                    }
                }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
            }

            public void Dispose()
            {
                listener.Stop();
                try
                {
                    if (!worker.Wait(TimeSpan.FromSeconds(6))) throw new TimeoutException("TLS fixture did not stop.");
                }
                finally { certificate.Dispose(); }
            }
        }
    }
}
