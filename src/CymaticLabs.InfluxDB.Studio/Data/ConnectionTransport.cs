using System;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace CymaticLabs.InfluxDB.Data
{
    // Legacy menu preference only; never installs a process-wide TLS callback.
    public static class V1TlsDefaults
    {
        public static bool AllowUntrusted { get; set; }
    }

    public sealed class ConnectionTlsPolicy
    {
        private volatile bool allowUntrustedCertificates;
        public bool AllowUntrustedCertificates
        {
            get { return allowUntrustedCertificates; }
            set { allowUntrustedCertificates = value; }
        }

        internal bool Validate(X509Certificate certificate, SslPolicyErrors errors)
        {
            // A missing certificate cannot be accepted, even for an explicitly untrusted connection.
            return certificate != null && (errors & SslPolicyErrors.RemoteCertificateNotAvailable) == 0
                && (errors == SslPolicyErrors.None || AllowUntrustedCertificates);
        }
    }

    internal static class ConnectionTransport
    {
        internal static HttpClient Create(ConnectionTlsPolicy policy, Uri endpoint = null,
            System.Net.Http.Headers.AuthenticationHeaderValue authorization = null, bool legacyAuthentication = false)
        {
            if (policy == null) throw new ArgumentNullException("policy");
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ServerCertificateCustomValidationCallback = (request, certificate, chain, errors) => policy.Validate(certificate, errors)
            };
            return new HttpClient(endpoint == null ? (HttpMessageHandler)handler : new EndpointHandler(endpoint, handler, authorization, legacyAuthentication));
        }

        private sealed class EndpointHandler : DelegatingHandler
        {
            private readonly Uri endpoint;
            private readonly System.Net.Http.Headers.AuthenticationHeaderValue authorization;
            private readonly bool legacyAuthentication;
            public EndpointHandler(Uri endpoint, HttpMessageHandler inner, System.Net.Http.Headers.AuthenticationHeaderValue authorization, bool legacyAuthentication) : base(inner)
            { this.endpoint = endpoint; this.authorization = authorization; this.legacyAuthentication = legacyAuthentication; }
            protected override System.Threading.Tasks.Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
            {
                var uri = request.RequestUri;
                if (uri.Scheme != endpoint.Scheme || uri.Authority != endpoint.Authority)
                    throw new InvalidOperationException("A request cannot leave the configured server endpoint.");
                var prefix = endpoint.AbsolutePath.TrimEnd('/');
                var target = new UriBuilder(uri);
                if (prefix.Length > 0 && !uri.AbsolutePath.StartsWith(prefix + "/", StringComparison.Ordinal))
                    target.Path = prefix + "/" + uri.AbsolutePath.TrimStart('/');
                if (legacyAuthentication)
                {
                    // The old library puts u/p into URLs. Use v1 Basic authentication instead.
                    target.Query = string.Join("&", System.Linq.Enumerable.Where(uri.Query.TrimStart('?').Split('&'), part =>
                    {
                        var key = Uri.UnescapeDataString(part.Split('=')[0]);
                        return !key.Equals("u", StringComparison.OrdinalIgnoreCase) && !key.Equals("p", StringComparison.OrdinalIgnoreCase);
                    }));
                    request.Headers.Authorization = authorization;
                }
                request.RequestUri = target.Uri;
                return base.SendAsync(request, cancellationToken);
            }
        }
    }
}
