using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AiUsageTaskbar
{
    /// <summary>Position and last known percentages. Never holds tokens.</summary>
    public sealed class State
    {
        /// <summary>Distance from the taskbar's left edge at 100% scale, or null for the default place.</summary>
        public int? Offset { get; set; }
        /// <summary>User's width, as pixels added to each gap at 100% scale.</summary>
        public float Extra { get; set; }
        /// <summary>Items the user turned off, such as "Codex.5h" or "Claude.week".</summary>
        public List<string> Hidden { get; set; }
        /// <summary>Show what is left instead of what is used.</summary>
        public bool Remaining { get; set; }
        public TextStyle Text { get; set; }
        public Dictionary<string, Usage> Last { get; set; }
        public State() { Last = new Dictionary<string, Usage>(); Hidden = new List<string>(); Text = new TextStyle(); Remaining = true; }

        static string FilePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AiUsageTaskbar", "state.json"); } }

        public static State Load()
        {
            try { return new JavaScriptSerializer().Deserialize<State>(File.ReadAllText(FilePath)) ?? new State(); }
            catch (Exception) { return new State(); } // first run or damaged file: start fresh
        }
        public void Save()
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)); File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(this)); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal static class Autostart
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "AiUsageTaskbar";
        static string Command { get { return "\"" + System.Windows.Forms.Application.ExecutablePath + "\""; } }
        public static bool Enabled
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(Key)) return k != null && string.Equals(k.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase); }
            set { using (var k = Registry.CurrentUser.CreateSubKey(Key)) { if (value) k.SetValue(Name, Command); else k.DeleteValue(Name, false); } }
        }
    }
}
