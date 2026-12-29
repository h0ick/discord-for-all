using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Text;

namespace DiscordLocal
{
    static class Tests
    {
        static int passed;
        static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            passed++;
        }

        static int Fixture(string arg)
        {
            if (!arg.StartsWith("--proxy-pac-url=data:application/x-ns-proxy-autoconfig;base64,")) return 10;
            string pac = Encoding.ASCII.GetString(Convert.FromBase64String(arg.Split(',')[1]));
            string proxy = Environment.GetEnvironmentVariable("all_proxy");
            return proxy != null && proxy.StartsWith("http://127.0.0.1:") &&
                Environment.GetEnvironmentVariable("http_proxy") == proxy &&
                Environment.GetEnvironmentVariable("https_proxy") == proxy &&
                pac.Contains("PROXY " + proxy.Substring(7)) &&
                pac.Contains("discord.media") && pac.Contains("return 'DIRECT'") ? 0 : 11;
        }

        static void TestLauncher(Relay relay)
        {
            string temp = Path.Combine(Path.GetTempPath(), "Discord Local " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            string[] dirs = { "app-1.0.9", "app-1.0.10", "app-1.0.11", "app-invalid" };
            string envBefore = Environment.GetEnvironmentVariable("all_proxy");
            try
            {
                Check(Launcher.FindClient(temp) == null, "empty installation");
                foreach (string dir in dirs)
                {
                    string path = Directory.CreateDirectory(Path.Combine(temp, dir)).FullName;
                    if (dir != "app-1.0.11")
                        File.Copy(Assembly.GetExecutingAssembly().Location, Path.Combine(path, "Discord.exe"));
                }
                string exe = Launcher.FindClient(temp);
                Check(exe == Path.Combine(temp, dirs[1], "Discord.exe"), "numeric version selection");
                using (var child = Process.Start(Launcher.StartInfo(exe, relay)))
                    Check(child.WaitForExit(5000) && child.ExitCode == 0, "process-local configuration");
                Check(Environment.GetEnvironmentVariable("all_proxy") == envBefore, "parent environment");
            }
            finally
            {
                foreach (string dir in dirs)
                {
                    string path = Path.Combine(temp, dir);
                    File.Delete(Path.Combine(path, "Discord.exe"));
                    if (Directory.Exists(path)) Directory.Delete(path);
                }
                Directory.Delete(temp);
            }
        }

        static void TestRecord(string name, bool split)
        {
            byte[] data = Encoding.ASCII.GetBytes("\u0001abc" + name + "xyz");
            byte[] record = new byte[] {22,3,1,0,(byte)data.Length}.Concat(data).ToArray();
            var input = new MemoryStream(record.Concat(new byte[] {42}).ToArray());
            byte[] output = Relay.FirstRecord(input, "updates.discord.com").GetAwaiter().GetResult();
            Check(input.ReadByte() == 42, "next record untouched");
            Check(output.Length == record.Length + (split ? 5 : 0), "record count");
            var bytes = new MemoryStream();
            for (int i=0; i<output.Length;)
            {
                int length = output[i+3] * 256 + output[i+4];
                Check(output[i] == 22 && length > 0, "record framing");
                bytes.Write(output, i+5, length);
                i += length+5;
            }
            Check(bytes.ToArray().SequenceEqual(data), "handshake bytes");
        }

        static TcpClient Tunnel(Relay relay, string authority, int expected)
        {
            var client = new TcpClient();
            client.ReceiveTimeout = client.SendTimeout = 15000;
            client.Connect(IPAddress.Loopback, int.Parse(relay.Address.Split(':')[1]));
            var stream = client.GetStream();
            byte[] request = Encoding.ASCII.GetBytes("CONNECT " + authority + " HTTP/1.1\r\n\r\n");
            stream.Write(request, 0, request.Length);
            string reply = "";
            while (!reply.EndsWith("\r\n\r\n") && reply.Length < 512)
            {
                int b = stream.ReadByte();
                if (b < 0) break;
                reply += (char)b;
            }
            Check(reply.StartsWith("HTTP/1.1 " + expected + " "), "CONNECT status");
            return client;
        }

        static void Online(Relay relay, string host)
        {
            using (var client = Tunnel(relay, host + ":443", 200))
            using (var tls = new SslStream(client.GetStream(), false))
            {
                tls.AuthenticateAsClient(host, null, SslProtocols.Tls12, false);
                Check(tls.IsAuthenticated && tls.IsEncrypted, "TLS");
                byte[] request = Encoding.ASCII.GetBytes("HEAD / HTTP/1.1\r\nHost: " + host + "\r\nConnection: close\r\n\r\n");
                tls.Write(request, 0, request.Length);
                string status = new StreamReader(tls).ReadLine();
                Check(status != null && status.StartsWith("HTTP/1."), "HTTPS response");
            }
        }

        static void TestSetup()
        {
            string root = Path.Combine(Path.GetTempPath(), "Local setup ü " + Guid.NewGuid().ToString("N"));
            string dest = Path.Combine(root, "Install");
            string desktop = Path.Combine(root, "Desktop");
            string source = Assembly.GetExecutingAssembly().Location;
            string exe = Path.Combine(dest, Setup.FileName);
            string shortcut = Path.Combine(desktop, Setup.LinkName);
            string other = Path.Combine(root, "Other");
            try
            {
                Check(Setup.Install(source, dest, desktop) == exe && File.Exists(exe), "per-user copy");
                Check(File.Exists(shortcut), "desktop shortcut");
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic entry = shell.CreateShortcut(shortcut);
                Check((string)entry.TargetPath == exe && String.IsNullOrEmpty(entry.Arguments), "link target");
                Check((string)entry.WorkingDirectory == dest, "working directory");
                Setup.Install(exe, dest, desktop);
                Setup.Install(source, dest, desktop);
                Check(Directory.GetFiles(desktop).Length == 1, "repeat install");
                File.Delete(shortcut);
                Setup.Install(exe, dest, desktop);
                Check(File.Exists(shortcut), "repair missing shortcut");
                bool conflict = false;
                try { Setup.Install(source, other, desktop); }
                catch (IOException) { conflict = true; }
                Check(conflict && (string)shell.CreateShortcut(shortcut).TargetPath == exe, "preserve unrelated link");
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(entry);
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
            finally
            {
                File.Delete(shortcut);
                File.Delete(exe);
                File.Delete(Path.Combine(other, Setup.FileName));
                foreach (string dir in new [] {desktop, dest, other, root})
                    if (Directory.Exists(dir)) Directory.Delete(dir);
            }
        }

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 1 && args[0].StartsWith("--proxy-pac-url=")) return Fixture(args[0]);
            try
            {
                foreach (int port in new[] {443,2053,2083,2087,2096,8443})
                    Check(Relay.Allowed("voice.discord.media", port), "voice port");
                Check(Relay.Allowed("updates.discord.com", 443), "updater");
                foreach (string host in new[] {"otherdiscord.com","discord.com.invalid","a..discord.gg","127.0.0.1","other.net"})
                    Check(!Relay.Allowed(host, 443), "domain boundaries");
                foreach (string ip in new[] {"::1","::ffff:127.0.0.1","fe80::1","127.0.0.1","10.1.1.1","192.168.0.2","169.254.1.1","100.64.0.1","172.16.0.1"})
                    Check(!Relay.PublicAddress(IPAddress.Parse(ip)), "private address");
                Check(!Resolver.Usable(IPAddress.Parse("195.175.254.2")), "block page v4");
                Check(!Resolver.Usable(IPAddress.Parse("2a01:358:4014:a00::3")), "block page v6");
                string json = "{\"Status\":0,\"Answer\":[{\"type\":1,\"data\":\"127.0.0.1\"}," +
                    "{\"type\":5,\"data\":\"alias.invalid\"},{\"type\":1,\"data\":\"1.1.1.1\"}]}";
                var ips = Resolver.ReadResponse(new MemoryStream(Encoding.UTF8.GetBytes(json)));
                Check(ips.Length == 1 && ips[0].ToString() == "1.1.1.1", "filtered DNS answers");
                TestSetup();
                TestRecord("updates.discord.com", true);
                TestRecord("unknown.invalid", false);
                using (var relay = new Relay())
                {
                    TestLauncher(relay);
                    foreach (var authority in new[]{"discord.com:2053","example.com:443","voice.discord.media:80","127.0.0.1:443"})
                        Tunnel(relay, authority, 403).Close();
                    if (args.Length == 1 && args[0] == "--online")
                    {
                        Online(relay, "updates.discord.com");
                        Online(relay, "discord.com");
                    }
                }
                Console.WriteLine("Passed {0} checks.", passed);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Check {0} failed ({1}).", passed+1, ex.GetType().Name);
                return 1;
            }
        }
    }
}
