using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DailyReader
{
    public sealed class Preferences
    {
        public string Voice { get; set; }
        public int Speed { get; set; }
        public int TextSize { get; set; }
        public string Appearance { get; set; }
        public bool Schedule { get; set; }
        public int Minutes { get; set; }
        public DateTime ArmedAt { get; set; }
        public string LastScheduledDay { get; set; }

        public Preferences() { Speed = 100; TextSize = 13; Minutes = 7 * 60; }
        public void Save() { LocalData.Save("settings.json", this); }

        public bool Due(DateTime now)
        {
            var local = now.Date.AddMinutes(Minutes);
            while (TimeZoneInfo.Local.IsInvalidTime(local)) local = local.AddMinutes(1);
            var due = TimeZoneInfo.Local.IsAmbiguousTime(local)
                ? new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified),
                    TimeZoneInfo.Local.GetAmbiguousTimeOffsets(local).Max()).UtcDateTime
                : local.ToUniversalTime();
            return Schedule && due > ArmedAt.ToUniversalTime() && now.ToUniversalTime() >= due &&
                LastScheduledDay != Library.Key(now);
        }
    }

    internal static class WindowsIntegration
    {
        public const string Protocol = "dailytextreader://read-today";
        public static readonly string UserSid = WindowsIdentity.GetCurrent().User.Value;
        private static string TaskName { get { return "Daily Reader - " + UserSid; } }
        private static string ExecutablePath { get { return typeof(WindowsIntegration).Assembly.Location; } }

        public const string WidgetStartupArgument = "--startup-widget";
        private static readonly string WidgetShortcut = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Daily Reader Widget.lnk");

        public static bool WidgetStartupEnabled { get { return File.Exists(WidgetShortcut); } }

        public static void SetWidgetStartup(bool enabled)
        {
            if (!enabled && !WidgetStartupEnabled) return;
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            dynamic shortcut = shell.CreateShortcut(WidgetShortcut);
            if (WidgetStartupEnabled && shortcut.Arguments != WidgetStartupArgument)
                throw new IOException("Another shortcut already uses the Daily Reader Widget name.");
            if (!enabled)
            {
                File.Delete(WidgetShortcut);
                return;
            }
            if (string.Equals((string)shortcut.TargetPath, ExecutablePath, StringComparison.OrdinalIgnoreCase)) return;
            shortcut.TargetPath = ExecutablePath;
            shortcut.Arguments = WidgetStartupArgument;
            shortcut.WorkingDirectory = Path.GetDirectoryName(ExecutablePath);
            shortcut.Description = "Show the Daily Text widget when you sign in to Windows";
            shortcut.Save();
        }

        public static void UpdateTask(bool enabled, int minutes)
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            service.Connect();
            dynamic folder = service.GetFolder("\\");
            if (!enabled)
            {
                try { folder.DeleteTask(TaskName, 0); }
                catch (COMException error)
                {
                    if (error.ErrorCode != unchecked((int)0x80070002)) throw;
                }
                return;
            }

            dynamic task = service.NewTask(0);
            task.RegistrationInfo.Description = "Reads the English daily scripture and commentary aloud.";
            task.Principal.UserId = UserSid;
            task.Principal.LogonType = 3; // Interactive token.
            task.Settings.StartWhenAvailable = true;
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.WakeToRun = false;
            task.Settings.ExecutionTimeLimit = "PT0S";
            dynamic daily = task.Triggers.Create(2);
            daily.DaysInterval = 1;
            daily.StartBoundary = DateTime.Today.AddMinutes(minutes).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            dynamic logon = task.Triggers.Create(9);
            logon.UserId = UserSid;
            dynamic action = task.Actions.Create(0);
            action.Path = ExecutablePath;
            action.Arguments = "--scheduled";
            action.WorkingDirectory = Path.GetDirectoryName(ExecutablePath);
            folder.RegisterTaskDefinition(TaskName, task, 6, UserSid, null, 3, null);
        }

        public static void CreateReadingShortcut()
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Read me the daily text.lnk");
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            dynamic shortcut = shell.CreateShortcut(path);
            shortcut.TargetPath = ExecutablePath;
            shortcut.Arguments = "--read-today";
            shortcut.Description = "Read today's daily text aloud";
            shortcut.Save();
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\dailytextreader"))
            {
                key.SetValue("", "URL:Daily Reader");
                key.SetValue("URL Protocol", "");
                using (var command = key.CreateSubKey(@"shell\open\command"))
                    command.SetValue("", "\"" + ExecutablePath + "\" \"%1\"");
            }
        }
    }

    internal static class SpokenText
    {
        private const string BookNames =
            "Gen:Genesis,Ex:Exodus,Exod:Exodus,Lev:Leviticus,Num:Numbers,Deut:Deuteronomy," +
            "Josh:Joshua,Jg:Judges,Judg:Judges,Sam:Samuel,Ki:Kings,Chron:Chronicles,Neh:Nehemiah," +
            "Ps:Psalm,Psalms:Psalm,Prov:Proverbs,Eccl:Ecclesiastes,Song of Sol:Song of Solomon," +
            "Isa:Isaiah,Jer:Jeremiah,Lam:Lamentations,Ezek:Ezekiel,Dan:Daniel,Hos:Hosea,Obad:Obadiah," +
            "Mic:Micah,Nah:Nahum,Hab:Habakkuk,Zeph:Zephaniah,Hag:Haggai,Zech:Zechariah,Mal:Malachi," +
            "Matt:Matthew,Rom:Romans,Cor:Corinthians,Gal:Galatians,Eph:Ephesians,Phil:Philippians," +
            "Col:Colossians,Thess:Thessalonians,Tim:Timothy,Philem:Philemon,Heb:Hebrews,Jas:James,Pet:Peter,Rev:Revelation";
        private static readonly System.Collections.Generic.Dictionary<string, string> Books = BookNames.Split(',')
            .Select(pair => pair.Split(':')).ToDictionary(pair => pair[0], pair => pair[1], StringComparer.OrdinalIgnoreCase);
        private static readonly Regex Book = new Regex(@"\b(?:([123])\s+)?(" +
            string.Join("|", Books.Keys.Concat(Books.Values).Concat(
                "Ruth Ezra Esther Job Joel Amos Jonah Mark Luke John Acts Titus Jude".Split(' ')).Distinct()
                .OrderByDescending(name => name.Length).Select(Regex.Escape)) + @")\.?(?=\s+\d)", RegexOptions.IgnoreCase);

        public static string Normalize(string text, bool commentary)
        {
            var value = Regex.Replace(text, @"\s+", " ");
            if (commentary)
                value = Regex.Replace(value, @"(?i)\s+(?:(?:wp?|g)\d{2}(?:\.\d{2})?|lff|cl|rr|it-\d|jy|lvs?|od|kr|ia|bhs?|cf|jr|jd|ip-\d|dp|re|si|ws|ypq|yp\d)\s+\d.*$", "");
            value = Regex.Replace(value, @"\([^()]*\)|\[[^\[\]]*\]", item =>
                Book.IsMatch(item.Value) || Regex.IsMatch(item.Value, @"(?i)\b\d+:\d+|\b(?:vss?\.?|verses?|chaps?\.?|chapters?)\s+\d+")
                    ? "" : item.Value);
            value = Regex.Replace(value, @"(?<=\d)\s*[–—]\s*(?=\d)", "-");
            value = Regex.Replace(value, @"([.!?][""”’]?)\s*[—–]\s*", "$1 ");
            value = Regex.Replace(value, @"\s*[—–]\s*|…|\.{3,}", ", ");
            value = Book.Replace(value, match =>
            {
                string full;
                var name = match.Groups[2].Value;
                var prefix = match.Groups[1].Success ? new[] { "", "First ", "Second ", "Third " }[int.Parse(match.Groups[1].Value)] : "";
                return prefix + (Books.TryGetValue(name, out full) ? full : name);
            });
            value = Regex.Replace(value, @"\b(Psalm )?(\d+):(\d+)((?:\s*[-,]\s*\d+(?![\d:]))*)", match =>
            {
                var tail = match.Groups[4].Value;
                var verses = Regex.Replace(match.Groups[3].Value + tail, @"\s*-\s*", " through ")
                    .Split(',').Select(verse => verse.Trim()).ToArray();
                var list = verses.Length == 1 ? verses[0] :
                    string.Join(", ", verses.Take(verses.Length - 1)) + " and " + verses.Last();
                return (match.Groups[1].Success ? "Psalm " : "chapter ") + match.Groups[2].Value +
                    (tail.Length == 0 ? ", verse " : ", verses ") + list;
            });
            value = Regex.Replace(value, @"(?i)\be\.g\.,?", "for example,");
            value = Regex.Replace(value, @"(?i)\bi\.e\.,?", "that is,");
            value = Regex.Replace(value, @"\s+([,.;:!?])", "$1");
            return Regex.Replace(value, @"\s+", " ").Trim();
        }
    }
}
