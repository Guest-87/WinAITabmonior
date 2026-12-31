using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace AiUsageTaskbar
{
    /// <summary>Runs the installed Claude Code, so that Claude Code itself signs in and renews its sign-in.</summary>
    public static class ClaudeCli
    {
        public static string Find()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var candidates = new List<string> { Path.Combine(home, ".local", "bin", "claude.exe") };
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(new[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries))
                foreach (var n in new[] { "claude.exe", "claude.cmd" })
                    try { candidates.Add(Path.Combine(d.Trim('"'), n)); } catch (ArgumentException) { } // malformed PATH entry
            // The Claude desktop app brings its own copy.
            candidates.Add(Newest(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude-code")));
            // The Store edition of the desktop app keeps it here, in a folder per package.
            var store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
            if (Directory.Exists(store)) candidates.AddRange(Directory.GetDirectories(store, "claude_*").Select(d => Newest(Path.Combine(d, "claude-code"))));
            return candidates.FirstOrDefault(p => p != null && File.Exists(p));
        }

        public static string Newest(string versionsDir)
        {
            if (!Directory.Exists(versionsDir)) return null;
            Version v;
            return new DirectoryInfo(versionsDir).GetDirectories().Where(d => Version.TryParse(d.Name, out v))
                .OrderByDescending(d => Version.Parse(d.Name))
                // Either <version>\claude.exe or <version>\<build>\claude.exe.
                .SelectMany(d => new[] { d }.Concat(d.GetDirectories().OrderByDescending(b => b.LastWriteTimeUtc)))
                .Select(d => Path.Combine(d.FullName, "claude.exe")).FirstOrDefault(File.Exists);
        }

        static ProcessStartInfo Command(string exe, string args)
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AiUsageTaskbar");
            Directory.CreateDirectory(dir);
            var cmd = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
            var i = new ProcessStartInfo(cmd ? "cmd.exe" : exe, cmd ? "/d /s /c \"\"" + exe + "\" " + args + "\"" : args) { UseShellExecute = false, WorkingDirectory = dir };
            // Settings inherited from another Claude session would point the CLI at that session's sign-in.
            foreach (var k in i.EnvironmentVariables.Keys.Cast<string>().ToList())
                if ((k.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) || k.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase)) && !k.Equals("CLAUDE_CONFIG_DIR", StringComparison.OrdinalIgnoreCase))
                    i.EnvironmentVariables.Remove(k);
            return i;
        }

        /// <summary>Has Claude Code look up its own usage, which renews an expired sign-in and sends no prompt to a model.</summary>
        public static bool RenewSignIn()
        {
            var exe = Find();
            if (exe == null) return false;
            var i = Command(exe, "-p /usage --settings \"{\\\"disableAllHooks\\\":true}\"");
            i.CreateNoWindow = true; i.RedirectStandardOutput = i.RedirectStandardError = i.RedirectStandardInput = true;
            try
            {
                using (var p = Process.Start(i))
                {
                    p.OutputDataReceived += (o, e) => { }; p.ErrorDataReceived += (o, e) => { };
                    p.BeginOutputReadLine(); p.BeginErrorReadLine(); p.StandardInput.Close();
                    // Not killed when slow: stopping it halfway through a renewal could lose the sign-in.
                    return p.WaitForExit(60000);
                }
            }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        /// <summary>Opens Claude Code's own sign-in in a console window. False when Claude Code isn't installed.</summary>
        public static bool StartSignIn()
        {
            var exe = Find();
            if (exe == null) return false;
            try { using (Process.Start(Command(exe, "auth login"))) return true; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }
    }
}
