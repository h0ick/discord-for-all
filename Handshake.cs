using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DiscordForAll
{
    // Retry only a complete first ClientHello, before any server bytes reach Discord.
    // The relay never consumes a later client record while selecting a strategy.
    sealed class Handshake
    {
        internal enum Mode { Records, Writes, Combined, Original }
        readonly ConcurrentDictionary<string, Mode> preferred = new ConcurrentDictionary<string, Mode>();
        internal const int Count = 4;

        internal static int Boundary(byte[] frame, string host)
        {
            int start = Encoding.ASCII.GetString(frame).IndexOf(host, 9, StringComparison.OrdinalIgnoreCase);
            int word = host.IndexOf("discord", StringComparison.OrdinalIgnoreCase);
            return start < 0 || word < 0 ? -1 : start + word + 3;
        }

        static void Record(Stream output, byte[] frame, int start, int count)
        {
            output.Write(frame, 0, 3);
            output.WriteByte((byte)(count >> 8));
            output.WriteByte((byte)count);
            output.Write(frame, start, count);
        }

        internal static byte[] Encode(byte[] frame, int cut, Mode mode)
        {
            if (mode == Mode.Original || mode == Mode.Writes) return frame;
            if (cut < 0 && mode == Mode.Records) return frame;
            using (var output = new MemoryStream(frame.Length + 10))
            {
                int start = 5;
                if (mode == Mode.Combined)
                {
                    Record(output, frame, start, 2);
                    start += 2;
                    if (cut < 0) cut = start + (frame.Length - start)/2;
                    else cut -= 2;
                }
                Record(output, frame, start, cut-start);
                Record(output, frame, cut, frame.Length-cut);
                return output.ToArray();
            }
        }

        static async Task WriteHello(Stream remote, byte[] frame, int cut, Mode mode, CancellationToken token)
        {
            byte[] bytes = Encode(frame, cut, mode);
            int offset = 0;
            if (mode == Mode.Writes || mode == Mode.Combined)
            {
                offset = mode == Mode.Combined ? 7 : (cut < 0 ? 6 : cut);
                await remote.WriteAsync(bytes, 0, offset).ConfigureAwait(false);
                await Task.Delay(20, token).ConfigureAwait(false);
            }
            await remote.WriteAsync(bytes, offset, bytes.Length-offset).ConfigureAwait(false);
        }

        internal static bool Complete(byte[] frame)
        {
            int size = (frame[6] << 16) | (frame[7] << 8) | frame[8];
            return size == frame.Length - 9;
        }

        internal async Task<TcpClient> Open(Stream local, string host, int port,
            Func<int,CancellationToken,Task<TcpClient>> dial, CancellationToken limit)
        {
            byte[] frame = await Relay.ReadHello(local).ConfigureAwait(false);
            bool complete = Complete(frame);
            int cut = Boundary(frame, host);
            string key = host + ":" + port;
            Mode best;
            preferred.TryGetValue(key, out best);
            for (int attempt = 0; attempt < (complete ? Count : 1); attempt++)
            {
                limit.ThrowIfCancellationRequested();
                Mode mode = complete ? (Mode)(((int)best + attempt) % Count) : Mode.Original;
                TcpClient candidate = null;
                bool keep = false;
                byte[] prefix = new byte[6];
                try
                {
                    try
                    {
                        candidate = await dial(attempt, limit).ConfigureAwait(false);
                        NetworkStream remote = candidate.GetStream();
                        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(limit))
                        using (wait.Token.Register(candidate.Close))
                        {
                            wait.CancelAfter(2100);
                            await WriteHello(remote, frame, cut, mode, wait.Token).ConfigureAwait(false);
                            // A multi-record ClientHello needs the rest of Discord's input.
                            if (!complete) { keep = true; return candidate; }
                            await Relay.ReadAll(remote, prefix, 0, prefix.Length).ConfigureAwait(false);
                            if (prefix[0] != 22 || prefix[1] != 3 || prefix[5] != 2) continue;
                        }
                    }
                    catch (IOException) { continue; }
                    catch (SocketException) { continue; }
                    catch (InvalidOperationException) { continue; }
                    catch (OperationCanceledException) { limit.ThrowIfCancellationRequested(); continue; }

                    // Do not retry after committing a response to the client.
                    await local.WriteAsync(prefix, 0, prefix.Length).ConfigureAwait(false);
                    if (preferred.Count < 256 || preferred.ContainsKey(key)) preferred[key] = mode;
                    keep = true;
                    return candidate;
                }
                finally { if (!keep && candidate != null) candidate.Close(); }
            }
            throw new IOException();
        }
    }
}
