using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace DiscordForAll
{
    static class Setup
    {
        internal const string LinkName = "Discord for All.lnk";
        internal const string FileName = "DiscordForAll.exe";

        internal static string Install(string source, string directory, string desktop)
        {
            if (String.IsNullOrEmpty(directory) || String.IsNullOrEmpty(desktop))
                throw new DirectoryNotFoundException();
            string exe = Path.GetFullPath(Path.Combine(directory, FileName));
            string shortcut = Path.Combine(desktop, LinkName);
            Directory.CreateDirectory(directory);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException();
            if (!String.Equals(Path.GetFullPath(source), exe, StringComparison.OrdinalIgnoreCase))
                CopyApp(source, exe);
            Directory.CreateDirectory(desktop);
            EnsureShortcut(shortcut, exe);
            RetireOldShortcut(directory, desktop);
            return exe;
        }

        // Migrate only the exact shortcut created by the previous launcher.
        static void RetireOldShortcut(string directory, string desktop)
        {
            string link = Path.Combine(desktop, "Discord Local.lnk");
            if (!File.Exists(link) || (File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0) return;
            string target = Path.GetFullPath(Path.Combine(directory, "..", "Discord Local", "DiscordLocal.exe"));
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            try
            {
                dynamic old = shell.CreateShortcut(link);
                bool ours;
                try
                {
                    ours = String.Equals((string)old.TargetPath, target, StringComparison.OrdinalIgnoreCase)
                        && (string)old.Arguments == "" && (string)old.Description == "Discord Local";
                }
                finally { Marshal.FinalReleaseComObject(old); }
                if (ours) File.Delete(link);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }

        static void CopyApp(string source, string exe)
        {
            if (File.Exists(exe))
            {
                if ((File.GetAttributes(exe) & FileAttributes.ReparsePoint) != 0) throw new IOException();
                var installed = AssemblyName.GetAssemblyName(exe);
                var current = AssemblyName.GetAssemblyName(source);
                if (installed.Name != current.Name || installed.Version > current.Version)
                    throw new IOException();
                if (installed.Version == current.Version && SameBytes(source, exe)) return;
            }

            string temp = exe + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(source, temp);
                if (!SameBytes(source, temp)) throw new IOException();
                if (File.Exists(exe)) File.Replace(temp, exe, null);
                else File.Move(temp, exe);
            }
            finally { File.Delete(temp); }
        }

        static bool SameBytes(string a, string b)
        {
            using (var first = File.OpenRead(a))
            using (var second = File.OpenRead(b))
            {
                if (first.Length != second.Length) return false;
                for (int c; (c = first.ReadByte()) != -1;)
                    if (c != second.ReadByte()) return false;
                return true;
            }
        }

        static void EnsureShortcut(string link, string exe)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            string temp = Path.Combine(Path.GetDirectoryName(exe), Guid.NewGuid().ToString("N") + ".lnk");
            try
            {
                if (File.Exists(link))
                {
                    dynamic old = shell.CreateShortcut(link);
                    try
                    {
                        if (!String.Equals((string)old.TargetPath, exe, StringComparison.OrdinalIgnoreCase))
                            throw new IOException();
                        if ((string)old.Arguments == "") return;
                    }
                    finally { Marshal.FinalReleaseComObject(old); }
                }
                dynamic entry = shell.CreateShortcut(temp);
                try
                {
                    entry.TargetPath = exe;
                    entry.WorkingDirectory = Path.GetDirectoryName(exe);
                    entry.Description = "Discord for All";
                    entry.IconLocation = exe + ",0";
                    entry.Save();
                }
                finally { Marshal.FinalReleaseComObject(entry); }
                File.Copy(temp, link, true);
            }
            finally
            {
                Marshal.FinalReleaseComObject(shell);
                File.Delete(temp);
            }
        }

        internal static string InstallForUser()
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (String.IsNullOrEmpty(root)) throw new DirectoryNotFoundException();
            return Install(Assembly.GetExecutingAssembly().Location,
                Path.Combine(root, "Programs", "Discord for All"),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        }
    }
}
