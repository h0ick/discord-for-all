using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DiscordForAll
{
    // One listener per launch. No system settings, credentials or traffic logs.
    sealed class Relay : IDisposable
    {
        static readonly string[] Domains = {
            "discord.com", "discord.gg", "discordapp.com", "discordapp.net",
            "discord.media", "discordcdn.com", "discordstatus.com", "discord.co",
            "discord.gift", "discord.new", "discordactivities.com", "discordsays.com",
            "discord-attachments-uploads-prd.storage.googleapis.com"
        };
        static readonly Regex Connect = new Regex(
            @"\ACONNECT ([a-z0-9.-]{1,253}):([0-9]{1,5}) HTTP/1\.[01]\r\n",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        readonly SemaphoreSlim slots = new SemaphoreSlim(128);
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        readonly Handshake handshake = new Handshake();
        readonly Task accepting;
        internal readonly string Address;

        internal Relay()
        {
            listener.ExclusiveAddressUse = true;
            listener.Start(64);
            Address = listener.LocalEndpoint.ToString();
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            accepting = AcceptLoop();
        }

        internal string Pac()
        {
            return "function FindProxyForURL(url, host) {" +
                "var domains=['" + string.Join("','", Domains) + "'];" +
                "for(var i=0;i<domains.length;i++){var d=domains[i];" +
                "if(host===d || dnsDomainIs(host,'.'+d))" +
                "return 'PROXY " + Address + "'+(d==='discord.media'?'; DIRECT':'');}" +
                "return 'DIRECT';}";
        }

        internal static bool Allowed(string host, int port)
        {
            foreach (string label in host.Split('.'))
                if (label.Length == 0 || label.Length > 63 || label[0] == '-' ||
                    label[label.Length-1] == '-') return false;
            if (port != 443)
                return host.EndsWith(".discord.media", StringComparison.Ordinal) &&
                    (port == 2053 || port == 2083 || port == 2087 || port == 2096 || port == 8443);
            foreach (string d in Domains)
                if (host == d || host.EndsWith("." + d, StringComparison.Ordinal)) return true;
            return false;
        }

        // Resolve once and connect to the checked address, never to a second lookup.
        internal static bool PublicAddress(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            byte[] b = ip.GetAddressBytes();
            if (b.Length == 16)
                return (b[0] & 0xe0) == 0x20 && !(b[0] == 0x20 && b[1] == 2) &&
                    !(b[0] == 0x20 && b[1] == 1 && ((b[2] == 0 && b[3] == 0) ||
                    (b[2] == 13 && b[3] == 184)));
            return b[0] != 0 && b[0] != 10 && b[0] != 127 && b[0] < 224 &&
                !(b[0] == 100 && b[1] >= 64 && b[1] <= 127) &&
                !(b[0] == 169 && b[1] == 254) &&
                !(b[0] == 172 && b[1] >= 16 && b[1] <= 31) &&
                !(b[0] == 192 && (b[1] == 168 || (b[1] == 0 && (b[2] == 0 || b[2] == 2)))) &&
                !(b[0] == 198 && (b[1] == 18 || b[1] == 19 || (b[1] == 51 && b[2] == 100))) &&
                !(b[0] == 203 && b[1] == 0 && b[2] == 113);
        }

        async Task AcceptLoop()
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { if (stop.IsCancellationRequested) return; else continue; }
                if (!slots.Wait(0)) { client.Close(); continue; }
                Serve(client);
            }
        }

        static async Task<TcpClient> Dial(IPAddress[] addresses, int port, int attempt, CancellationToken limit)
        {
            for (int i = 0; i < Math.Min(addresses.Length, 2); i++)
            {
                IPAddress ip = addresses[(i+attempt) % addresses.Length];
                if (!PublicAddress(ip)) continue;
                limit.ThrowIfCancellationRequested();
                TcpClient target = null;
                bool success = false;
                try
                {
                    target = new TcpClient(ip.AddressFamily);
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(limit))
                    using (timeout.Token.Register(target.Close))
                    {
                        timeout.CancelAfter(1250);
                        await target.ConnectAsync(ip, port).ConfigureAwait(false);
                        target.NoDelay = true;
                        success = true;
                        return target;
                    }
                }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
                finally { if (!success && target != null) target.Close(); }
            }
            throw new IOException();
        }

        // Consume only the CONNECT header. ClientHello can arrive in the same TCP segment.
        static async Task<string> Header(Stream stream)
        {
            byte[] b = new byte[16384];
            for (int i=0; i<b.Length; i++)
            {
                if (await stream.ReadAsync(b, i, 1).ConfigureAwait(false) == 0) break;
                if (i >= 3 && b[i-3] == 13 && b[i-2] == 10 && b[i-1] == 13 && b[i] == 10)
                    return Encoding.ASCII.GetString(b, 0, i+1);
            }
            throw new IOException();
        }

        internal static async Task ReadAll(Stream stream, byte[] data, int offset, int count)
        {
            while (count > 0)
            {
                int n = await stream.ReadAsync(data, offset, count).ConfigureAwait(false);
                if (n == 0) throw new EndOfStreamException();
                offset += n;
                count -= n;
            }
        }

        internal static async Task<byte[]> ReadHello(Stream stream)
        {
            byte[] h = new byte[5];
            await ReadAll(stream, h, 0, 5).ConfigureAwait(false);
            int n = (h[3] << 8) | h[4];
            if (h[0] != 22 || h[1] != 3 || n < 4 || n > 16384) throw new IOException();
            byte[] frame = new byte[n + 5];
            Buffer.BlockCopy(h, 0, frame, 0, 5);
            await ReadAll(stream, frame, 5, n).ConfigureAwait(false);
            if (frame[5] != 1) throw new IOException();
            return frame;
        }

        static async Task Copy(Stream from, Stream to)
        {
            try { await from.CopyToAsync(to, 32768).ConfigureAwait(false); }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        static Task Reply(Stream stream, string status)
        {
            byte[] b = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\n\r\n");
            return stream.WriteAsync(b, 0, b.Length);
        }

        async void Serve(TcpClient client)
        {
            TcpClient target = null;
            try
            {
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
                using (limit.Token.Register(client.Close))
                {
                    limit.CancelAfter(15000);
                    client.NoDelay = true;
                    NetworkStream local = client.GetStream();
                    Match match = Connect.Match(await Header(local).ConfigureAwait(false));
                    string host = match.Groups[1].Value.ToLowerInvariant();
                    int port;
                    if (!match.Success || !int.TryParse(match.Groups[2].Value, out port) ||
                        !Allowed(host, port))
                    {
                        await Reply(local, "403 Forbidden").ConfigureAwait(false);
                        return;
                    }
                    await Reply(local, "200 Connection Established").ConfigureAwait(false);
                    var route = new Resolver.Route(host);
                    target = await handshake.Open(local, host, port, async (attempt, token) => {
                        var ips = await route.Addresses(attempt, token).ConfigureAwait(false);
                        return await Dial(ips, port, attempt, token).ConfigureAwait(false);
                    }, limit.Token).ConfigureAwait(false);
                    NetworkStream remote = target.GetStream();
                    limit.CancelAfter(Timeout.Infinite);
                    await Task.WhenAny(Copy(local, remote), Copy(remote, local)).ConfigureAwait(false);
                }
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (InvalidOperationException) { }
            catch (OperationCanceledException) { }
            catch (System.Runtime.Serialization.SerializationException) { }
            catch (FormatException) { }
            catch (System.Xml.XmlException) { }
            catch (ArgumentException) { }
            finally
            {
                client.Close();
                if (target != null) target.Close();
                slots.Release();
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
            accepting.Wait(1000);
        }
    }
}
