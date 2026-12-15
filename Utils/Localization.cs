using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace YTPlayer
{
    /// <summary>
    /// English source strings are the message IDs and the fallback. Only translate
    /// templates, never the user data or protocol identifiers substituted into them.
    /// Shared by the player, launcher and updater.
    /// </summary>
    internal static class L
    {
        // English remains the source and the fallback for missing translations.
        internal const string DefaultLanguage = "en-US";
        internal const string ResourcePrefix = "YTPlayer.Languages.";
        private static readonly Regex FormatSlot = new Regex(@"\{\d+(?:,-?\d+)?(?::[^{}]+)?\}", RegexOptions.CultureInvariant);
        private static readonly LanguagePack English = new LanguagePack { Locale = DefaultLanguage, Name = "English" };
        private static readonly Lazy<Dictionary<string, LanguagePack>> Languages =
            new Lazy<Dictionary<string, LanguagePack>>(LoadLanguages);

        // Capture Windows' display culture before Initialize changes the UI
        // culture. Regional formats and the OS installation language can differ.
        internal static string SystemLanguage { get; } = MatchDisplayLanguage(CultureInfo.CurrentUICulture);

        internal static string MatchDisplayLanguage(CultureInfo display)
        {
            var available = Languages.Value;
            if (available.TryGetValue(display.Name, out var exact)) return exact.Locale;

            // For example, zh-HK and zh-TW can use the built-in zh-CN pack.
            string language = display.TwoLetterISOLanguageName;
            return available.Values.FirstOrDefault(pack =>
                pack.Culture.TwoLetterISOLanguageName == language)?.Locale ?? DefaultLanguage;
        }

        // Publish a whole, fully validated catalog in one assignment. Worker threads
        // that format a message during a switch use a consistent language and culture.
        private static volatile LanguagePack _current = Languages.Value[SystemLanguage];
        internal static string Language => _current.Locale;
        internal static CultureInfo Culture => _current.Culture;

        [DataContract]
        private sealed class LanguagePack
        {
            [DataMember(Name = "locale")] public string Locale { get; set; } = string.Empty;
            [DataMember(Name = "name")] public string Name { get; set; } = string.Empty;
            [DataMember(Name = "strings")] public Dictionary<string, string>? Strings { get; set; }
            internal CultureInfo Culture => CultureInfo.GetCultureInfo(Locale);

            internal string Translate(string source, string? context)
            {
                if (Strings == null) return source;
                string key = context == null ? source : "[" + context + "] " + source;
                return Strings.TryGetValue(key, out string? translation) ? translation : source;
            }
        }

        internal static void Initialize(string? requested)
        {
            string language = string.IsNullOrWhiteSpace(requested) ? SystemLanguage : requested!.Trim();
            var selected = Languages.Value.TryGetValue(language, out var pack) ? pack : English;

            // Don't change CurrentCulture. Formatting protocol numbers and storage
            // keys must be independent of the interface language.
            CultureInfo.DefaultThreadCurrentUICulture = selected.Culture;
            CultureInfo.CurrentUICulture = selected.Culture;
            _current = selected;
        }

        internal static IReadOnlyDictionary<string, string> AvailableLanguages() =>
            Languages.Value.ToDictionary(pair => pair.Key, pair => pair.Value.Name, StringComparer.OrdinalIgnoreCase);

        private static Dictionary<string, LanguagePack> LoadLanguages()
        {
            var result = new Dictionary<string, LanguagePack>(StringComparer.OrdinalIgnoreCase)
            {
                [DefaultLanguage] = English
            };
            var assembly = typeof(L).Assembly;
            foreach (string resource in assembly.GetManifestResourceNames().OrderBy(name => name, StringComparer.Ordinal))
            {
                if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal) ||
                    !resource.EndsWith(".json", StringComparison.Ordinal)) continue;
                try
                {
                    using var stream = assembly.GetManifestResourceStream(resource);
                    if (stream == null) continue;
                    var pack = ReadJson<LanguagePack>(stream);
                    if (pack?.Strings == null || string.IsNullOrWhiteSpace(pack.Locale) ||
                        string.IsNullOrWhiteSpace(pack.Name) || result.ContainsKey(pack.Locale) ||
                        resource != ResourcePrefix + pack.Locale + ".json") continue;
                    _ = pack.Culture;
                    foreach (var entry in pack.Strings.ToArray())
                    {
                        if (string.IsNullOrWhiteSpace(entry.Key) || string.IsNullOrWhiteSpace(entry.Value) ||
                            !HasMatchingSlots(entry.Key, entry.Value)) pack.Strings.Remove(entry.Key);
                    }
                    if (pack.Strings.Count != 0) result.Add(pack.Locale, pack);
                }
                catch (Exception ex) when (ex is IOException or SerializationException or ArgumentException or System.Xml.XmlException)
                {
                    Debug.WriteLine("[Language] " + resource + " " + ex.Message);
                }
            }
            return result;
        }

        private static TData? ReadJson<TData>(Stream stream) where TData : class
        {
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
            using var data = new MemoryStream(Encoding.UTF8.GetBytes(reader.ReadToEnd()));
            var serializer = new DataContractJsonSerializer(typeof(TData), new DataContractJsonSerializerSettings
            {
                UseSimpleDictionaryFormat = true
            });
            return serializer.ReadObject(data) as TData;
        }

        internal static bool HasMatchingSlots(string original, string translated)
        {
            if (original.IndexOf('{') < 0 && translated.IndexOf('{') < 0 &&
                original.IndexOf('}') < 0 && translated.IndexOf('}') < 0) return true;
            static IEnumerable<string> Slots(string input) =>
                FormatSlot.Matches(input).Cast<Match>().Select(match => match.Value).OrderBy(s => s, StringComparer.Ordinal);
            return Slots(original).SequenceEqual(Slots(translated), StringComparer.Ordinal)
                && StripSlots(original) == StripSlots(translated);
            static string StripSlots(string input) =>
                new string(FormatSlot.Replace(input, "").Where(c => c == '{' || c == '}').ToArray());
        }

        internal static string T(string source, string? context = null) => _current.Translate(source, context);

        internal static string F(FormattableString text, string? context = null)
        {
            var pack = _current;
            var template = pack.Translate(text.Format, context);
            try { return string.Format(pack.Culture, template, text.GetArguments()); }
            catch (FormatException) { return text.ToString(pack.Culture); }
        }

#if NET48
        private static Preferences? ReadPreferences(string path)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return ReadJson<Preferences>(file);
        }

        // Read only the relevant fields without introducing a JSON assembly
        // dependency before the launcher has verified the installed runtime.
        [DataContract]
        private sealed class Preferences
        {
            [DataMember] public string? Mode { get; set; }
            [DataMember] public string? UserDataDirectory { get; set; }
            [DataMember] public string? UiLanguage { get; set; }
        }

        internal static void InitializeFromProfile(string applicationRoot)
        {
            string? requested = null;
            try
            {
                string directory = applicationRoot;
                const string pointerName = "YTPlayer.storage.json";
                string pointerFile = Path.Combine(applicationRoot, "libs", pointerName);
                if (!File.Exists(pointerFile)) pointerFile = Path.Combine(applicationRoot, pointerName);
                if (File.Exists(pointerFile))
                {
                    var pointer = ReadPreferences(pointerFile);
                    if (pointer != null && string.Equals(pointer.Mode, "CurrentUser", StringComparison.OrdinalIgnoreCase))
                        directory = !string.IsNullOrWhiteSpace(pointer.UserDataDirectory) ? pointer.UserDataDirectory! :
                            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "YTPlayer");
                }
                string config = Path.Combine(directory, "config.json");
                if (File.Exists(config)) requested = ReadPreferences(config)?.UiLanguage;
            }
            catch (Exception ex) { Debug.WriteLine("[Language] " + ex.Message); }
            Initialize(requested);
        }
#endif
    }
}
