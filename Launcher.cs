using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("Discord Local")]
[assembly: AssemblyProduct("Discord Local")]
[assembly: AssemblyDescription("Unofficial portable launcher for Discord Stable")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace DiscordLocal
{
    static class Launcher
    {
        static string Text(string english, string turkish)
        {
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr" ? turkish : english;
        }

        internal static string FindClient(string root)
        {
            if (!Directory.Exists(root)) return null;
            Version latest = null;
            string result = null;
            foreach (string folder in Directory.EnumerateDirectories(root, "app-*"))
            {
                string name = Path.GetFileName(folder);
                Version version;
                if (name.Length <= 4 || !Version.TryParse(name.Substring(4), out version)) continue;
                string exe = Path.Combine(folder, "Discord.exe");
                if (File.Exists(exe) && (latest == null || version > latest))
                {
                    result = exe;
                    latest = version;
                }
            }
            return result;
        }

        internal static ProcessStartInfo StartInfo(string exe, Relay relay)
        {
            string pac = Convert.ToBase64String(Encoding.ASCII.GetBytes(relay.Pac()));
            var info = new ProcessStartInfo(exe, "--proxy-pac-url=data:application/x-ns-proxy-autoconfig;base64," + pac);
            info.UseShellExecute = false;
            info.WorkingDirectory = Path.GetDirectoryName(exe);
            foreach (string key in new [] {"http_proxy", "https_proxy", "all_proxy"})
            {
                info.EnvironmentVariables.Remove(key);
                info.EnvironmentVariables.Add(key, "http://" + relay.Address);
            }
            info.EnvironmentVariables.Remove("no_proxy");
            return info;
        }

        static bool IsRunning()
        {
            bool active = false;
            using (var self = Process.GetCurrentProcess())
            {
                foreach (Process process in Process.GetProcessesByName("Discord"))
                {
                    using (process)
                    {
                        try { active |= process.SessionId == self.SessionId && !process.HasExited; }
                        catch (InvalidOperationException) { }
                    }
                }
            }
            return active;
        }

        [STAThread]
        static int Main()
        {
            Application.EnableVisualStyles();
            try
            {
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Discord");
                while (IsRunning())
                {
                    string quit = Text("Discord is already running. Quit Discord from the system tray, then choose Retry.",
                        "Discord zaten açık. Saatin yanındaki Discord simgesine sağ tıklayıp Discord'dan çık, ardından Yeniden Dene'yi seç.");
                    if (MessageBox.Show(quit, "Discord Local", MessageBoxButtons.RetryCancel,
                        MessageBoxIcon.Information) != DialogResult.Retry) return 1;
                }
                string exe = FindClient(root);
                if (exe == null)
                {
                    MessageBox.Show(Text("Install the stable Windows desktop app from discord.com/download first.",
                        "Önce discord.com/download adresinden Windows için standart Discord uygulamasını kur."),
                        "Discord Local", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 2;
                }
                using (var relay = new Relay())
                using (var discord = Process.Start(StartInfo(exe, relay)))
                {
                    discord.WaitForExit();
                }
                return 0;
            }
            catch (Exception)
            {
                MessageBox.Show(Text("Could not start Discord. Check the desktop installation and try again.",
                    "Discord açılamadı. Masaüstü kurulumunu kontrol edip tekrar dene."),
                    "Discord Local", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 3;
            }
        }
    }
}
