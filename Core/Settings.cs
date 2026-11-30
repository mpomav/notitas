using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Windows.Input;
using Microsoft.Win32;

namespace Notitas
{
    /// <summary>Everything lives beside the exe so the app stays portable.</summary>
    public static class Paths
    {
        public static string Exe { get; } = Assembly.GetEntryAssembly().Location;
        public static string Data { get; } = ResolveDataFolder();
        public static string DefaultNotes => Path.Combine(Data, "notas");
        public static string Config => Path.Combine(Data, "config.json");
        public static string Layout => Path.Combine(Data, "layout.json");
        public static string ErrorLog => Path.Combine(Data, "error.log");

        private static string ResolveDataFolder()
        {
            var beside = Path.Combine(Path.GetDirectoryName(Exe), "datos");
            try
            {
                Directory.CreateDirectory(beside);
                var probe = Path.Combine(beside, ".probe");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return beside;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Read-only location (a USB lock, Program Files): fall back to the user profile.
                var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Notitas");
                Directory.CreateDirectory(fallback);
                return fallback;
            }
        }
    }

    [DataContract]
    public sealed class Config
    {
        public const string DefaultHotkeyNew = "Ctrl+Alt+N";
        public const string DefaultHotkeyPanel = "Ctrl+Alt+K";
        public const string DefaultHotkeyFront = "Ctrl+Alt+F";
        public const string DefaultHotkeyDesktop = "Ctrl+Alt+D";

        /// <summary>Null means the default folder beside the exe, which moves with it.</summary>
        [DataMember] public string NotesFolder { get; set; }
        [DataMember] public string DefaultColor { get; set; } = Palette.DefaultKey;
        [DataMember] public bool WelcomeShown { get; set; }
        [DataMember] public string ThemeMode { get; set; } = "system";
        [DataMember] public string HotkeyNew { get; set; } = DefaultHotkeyNew;
        [DataMember] public string HotkeyPanel { get; set; } = DefaultHotkeyPanel;
        [DataMember] public string HotkeyFront { get; set; } = DefaultHotkeyFront;
        [DataMember] public string HotkeyDesktop { get; set; } = DefaultHotkeyDesktop;

        public string EffectiveNotesFolder => ValidateFolder(NotesFolder) ?? Paths.DefaultNotes;
        public string EffectiveTheme => NormalizeTheme(ThemeMode);
        public string EffectiveHotkeyNew => HotkeySpec.Normalize(HotkeyNew, DefaultHotkeyNew);
        public string EffectiveHotkeyPanel => HotkeySpec.Normalize(HotkeyPanel, DefaultHotkeyPanel);
        public string EffectiveHotkeyFront => HotkeySpec.Normalize(HotkeyFront, DefaultHotkeyFront);
        public string EffectiveHotkeyDesktop => HotkeySpec.Normalize(HotkeyDesktop, DefaultHotkeyDesktop);

        private static string NormalizeTheme(string mode) =>
            mode == "light" || mode == "dark" ? mode : "system";

        private static string ValidateFolder(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return null;
            try
            {
                if (folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || folder.Contains("\"")) return null;
                var full = Path.GetFullPath(folder);
                return Path.IsPathRooted(full) ? full : null;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException || e is SecurityException)
            {
                return null;
            }
        }

        public static Config Load()
        {
            var cfg = Json.Read<Config>(Paths.Config) ?? new Config();
            if (string.IsNullOrEmpty(cfg.DefaultColor)) cfg.DefaultColor = Palette.DefaultKey;
            if (string.IsNullOrEmpty(cfg.ThemeMode)) cfg.ThemeMode = "system";
            return cfg;
        }

        public void Save() => Json.Write(Paths.Config, this);
    }

    /// <summary>Parses and formats global hotkey strings like "Ctrl+Alt+N".</summary>
    public struct HotkeySpec
    {
        public int Modifiers { get; set; }
        public Key Key { get; set; }
        public string Label { get; set; }

        public static bool TryParse(string text, out HotkeySpec spec)
        {
            spec = default(HotkeySpec);
            if (string.IsNullOrWhiteSpace(text)) return false;

            var parts = text.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(p => p.Trim())
                            .Where(p => p.Length > 0)
                            .ToArray();
            if (parts.Length < 2) return false;

            var mods = 0;
            var key = Key.None;
            foreach (var part in parts)
            {
                switch (part.ToLowerInvariant())
                {
                    case "ctrl":
                    case "control": mods |= Native.MOD_CONTROL; break;
                    case "alt": mods |= Native.MOD_ALT; break;
                    case "shift": mods |= Native.MOD_SHIFT; break;
                    case "win": mods |= Native.MOD_WIN; break;
                    default:
                        if (key != Key.None) return false;
                        if (!TryParseKey(part, out key)) return false;
                        break;
                }
            }

            if (mods == 0 || key == Key.None) return false;
            spec = new HotkeySpec { Modifiers = mods, Key = key, Label = Format(mods, key) };
            return true;
        }

        public static string Normalize(string text, string fallback) =>
            TryParse(text, out var spec) ? spec.Label : fallback;

        public static string Format(int mods, Key key)
        {
            var parts = new List<string>();
            if ((mods & Native.MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((mods & Native.MOD_ALT) != 0) parts.Add("Alt");
            if ((mods & Native.MOD_SHIFT) != 0) parts.Add("Shift");
            if ((mods & Native.MOD_WIN) != 0) parts.Add("Win");
            parts.Add(FormatKey(key));
            return string.Join("+", parts);
        }

        private static bool TryParseKey(string token, out Key key)
        {
            if (token.Length == 1 && token[0] >= '0' && token[0] <= '9')
                return Enum.TryParse("D" + token, true, out key);
            return Enum.TryParse(token, true, out key) && key != Key.None;
        }

        private static string FormatKey(Key key)
        {
            var name = key.ToString();
            if (name.Length == 2 && name[0] == 'D' && char.IsDigit(name[1])) return name.Substring(1);
            return name;
        }
    }

    [DataContract]
    public sealed class NoteLayout
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public bool OnDesktop { get; set; }
        [DataMember] public bool Collapsed { get; set; }
        [DataMember] public bool Topmost { get; set; }
        [DataMember] public double Width { get; set; }
        [DataMember] public double Height { get; set; }
        [DataMember] public int? X { get; set; }
        [DataMember] public int? Y { get; set; }
        [DataMember] public double Opacity { get; set; }
        [DataMember] public double FontSize { get; set; }
    }

    public static class Autostart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "Notitas";

        public static bool Enabled
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                        return string.Equals(key?.GetValue(ValueName) as string, Quoted, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception e) when (e is SecurityException || e is UnauthorizedAccessException)
                {
                    return false;
                }
            }
            set
            {
                try
                {
                    using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                    {
                        if (key == null) return;
                        if (value) key.SetValue(ValueName, Quoted);
                        else key.DeleteValue(ValueName, false);
                    }
                }
                catch (Exception e) when (e is SecurityException || e is UnauthorizedAccessException)
                {
                    // Blocked by policy; caller can re-read Enabled to reflect actual state.
                }
            }
        }

        private static string Quoted => "\"" + Paths.Exe + "\"";
    }

    public static class Json
    {
        private static readonly DataContractJsonSerializerSettings Options =
            new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true };

        public static T Read<T>(string path) where T : class
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    return (T)new DataContractJsonSerializer(typeof(T), Options).ReadObject(stream);
            }
            catch (SerializationException)
            {
                try { File.Copy(path, path + ".corrupt.bak", true); } catch (IOException) { }
                return null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        public static void Write<T>(string path, T value)
        {
            var temp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                using (var stream = File.Create(temp))
                    new DataContractJsonSerializer(typeof(T), Options).WriteObject(stream, value);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
                throw;
            }
        }

        public static List<NoteLayout> ReadLayout() => Read<List<NoteLayout>>(Paths.Layout) ?? new List<NoteLayout>();
    }
}
