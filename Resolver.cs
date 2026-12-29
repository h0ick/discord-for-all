using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DiscordForAll
{
    static class Resolver
    {
        // These are shared block-page addresses observed for multiple Discord hosts.
        static readonly IPAddress BlockV4 = IPAddress.Parse("195.175.254.2");
        static readonly IPAddress BlockV6 = IPAddress.Parse("2a01:358:4014:a00::3");

        internal static bool Usable(IPAddress ip)
        {
            return Relay.PublicAddress(ip) && !ip.Equals(BlockV4) && !ip.Equals(BlockV6);
        }

        [DataContract]
        sealed class Answer
        {
            [DataMember] public int type { get; set; }
            [DataMember] public string data { get; set; }
        }

        [DataContract]
        sealed class Response
        {
            [DataMember] public Answer[] Answer { get; set; }
            [DataMember] public int Status { get; set; }
        }

        internal static IPAddress[] ReadResponse(Stream stream)
        {
            var serializer = new DataContractJsonSerializer(typeof(Response));
            var result = (Response)serializer.ReadObject(stream);
            if (result == null || result.Status != 0 || result.Answer == null)
                return new IPAddress[0];
            return result.Answer.Where(a => a != null && a.type == 1)
                .Select(a => IPAddress.Parse(a.data))
                .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork && Usable(ip))
                .Distinct().ToArray();
        }

        internal sealed class Route
        {
            readonly string host;
            IPAddress[] addresses = new IPAddress[0];
            bool triedFallback;

            internal Route(string name) { host = name; }

            internal async Task<IPAddress[]> Addresses(int attempt, CancellationToken limit)
            {
                if (attempt == 0)
                {
                    var lookup = Dns.GetHostAddressesAsync(host);
                    if (await Task.WhenAny(lookup, Task.Delay(2500, limit)).ConfigureAwait(false) == lookup)
                    {
                        try { addresses = (await lookup.ConfigureAwait(false)).Where(Usable).ToArray(); }
                        catch (SocketException) { }
                    }
                }
                // A plausible public DNS answer can also be a block page.
                if (!triedFallback && (attempt > 0 || addresses.Length == 0))
                {
                    triedFallback = true;
                    foreach (string server in new [] { "1.1.1.1", "1.0.0.1" })
                    {
                        limit.ThrowIfCancellationRequested();
                        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(limit))
                        {
                            wait.CancelAfter(1800);
                            try
                            {
                                var extra = await Encrypted(host, server, wait.Token).ConfigureAwait(false);
                                if (extra.Length > 0)
                                {
                                    addresses = extra;
                                    break;
                                }
                            }
                            catch (WebException) { }
                            catch (IOException) { }
                            catch (OperationCanceledException) { limit.ThrowIfCancellationRequested(); }
                            catch (SerializationException) { }
                            catch (FormatException) { }
                        }
                    }
                }
                return addresses;
            }
        }

        static async Task<IPAddress[]> Encrypted(string host, string server, CancellationToken limit)
        {
            var uri = "https://" + server + "/dns-query?type=A&name=" + Uri.EscapeDataString(host);
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Method = "GET";
            request.Accept = "application/dns-json";
            request.AllowAutoRedirect = false;
            request.Proxy = null;
            request.ServicePoint.ConnectionLimit = 16;
            using (limit.Register(request.Abort))
            using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
            using (var stream = response.GetResponseStream())
            using (var body = new MemoryStream())
            {
                if (response.StatusCode != HttpStatusCode.OK) throw new IOException();
                var buffer = new byte[4096];
                int n;
                while ((n = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                {
                    if (body.Length + n > 65536) throw new IOException();
                    body.Write(buffer, 0, n);
                }
                body.Position = 0;
                return ReadResponse(body);
            }
        }
    }
}
