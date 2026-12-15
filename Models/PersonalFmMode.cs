using System;
using System.Collections.Generic;
using System.Linq;

namespace YTPlayer.Models
{
    /// <summary>Validated request choices for /api/v1/radio/get; wire spelling is case-sensitive.</summary>
    public sealed class PersonalFmMode
    {
        public string Mode { get; }
        public string? SubMode { get; }
        private readonly Func<string> _name;
        private readonly Func<string>? _group;
        public string Name => _name();
        public string? Group => _group?.Invoke();
        public string Key => SubMode == null ? Mode : Mode + ":" + SubMode;

        private PersonalFmMode(string mode, string? subMode, Func<string> name, Func<string>? group = null)
        {
            Mode = mode;
            SubMode = subMode;
            _name = name;
            _group = group;
        }

        // Source: api-enhanced/module/personal_fm_mode.js and its mode documentation.
        // Keep these tokens verbatim, including ORIGINAL_MUSICIAL and FRANCH.
        public static IReadOnlyList<PersonalFmMode> All { get; } = Array.AsReadOnly(new[]
        {
            new PersonalFmMode("DEFAULT", null, () => L.T("Default")),
            new PersonalFmMode("FAMILIAR", null, () => L.T("Familiar")),
            new PersonalFmMode("EXPLORE", null, () => L.T("Explore")),
            new PersonalFmMode("PUZZLE_MODE_RCMD", null, () => L.T("Puzzle")),
            new PersonalFmMode("SCENE_RCMD", "EXERCISE", () => L.T("Exercise"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "FOCUS", () => L.T("Focus"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "NIGHT_EMO", () => L.T("Melancholy"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "SLEEP_HELP", () => L.T("Sleep"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "RELAX", () => L.T("Relax"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "CHEERFUL", () => L.T("Cheerful"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "LYRICAL", () => L.T("Lyrical"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "CURE", () => L.T("Relaxation"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "SWEET", () => L.T("Love songs"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "RHYTHM_BLUES", () => "R&B", () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "RAINY", () => L.T("Rainy day"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "GAMES", () => L.T("Gaming"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "RAP", () => L.T("Rap"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "K_POP", () => "K-Pop", () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "ORIGINAL_MUSICIAL", () => L.T("Hidden gems"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "ELECTRONIC", () => L.T("Electronic dance"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "COMMUTE", () => L.T("Travel"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "TAKE_SHOWER", () => L.T("Shower"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "COFFEE_SHOP", () => L.T("Café"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "ROCK", () => L.T("Rock"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "INSPIRATIONAL", () => L.T("Motivation"), () => L.T("Activities and moods")),
            new PersonalFmMode("SCENE_RCMD", "CHINESE", () => L.T("Chinese", "music category"), () => L.T("Languages and regions")),
            new PersonalFmMode("SCENE_RCMD", "ENGLISH", () => L.T("Western"), () => L.T("Languages and regions")),
            new PersonalFmMode("SCENE_RCMD", "YUEYU", () => L.T("Cantonese"), () => L.T("Languages and regions")),
            new PersonalFmMode("SCENE_RCMD", "MANYAO", () => L.T("Slow dance DJ"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "JINGDIAN", () => L.T("Classics"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "LIGHT", () => L.T("Easy listening"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "GUOFENG", () => L.T("Chinese style"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "FOLK", () => L.T("Folk"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "ACG", () => L.T("Anime and games"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "GUDIAN", () => L.T("Classical"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "JAZZ", () => L.T("Jazz"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "JAPANESE", () => L.T("Japanese", "Personal FM"), () => L.T("Languages and regions")),
            new PersonalFmMode("SCENE_RCMD", "GLOBAL", () => L.T("Global"), () => L.T("Languages and regions")),
            new PersonalFmMode("SCENE_RCMD", "FRANCH", () => L.T("French"), () => L.T("Languages and regions")),
            new PersonalFmMode("SCENE_RCMD", "BLUE", () => L.T("Blues"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "DANCE", () => L.T("Dance"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "LATIN", () => L.T("Latin"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "PUNK", () => L.T("Funk"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "COUNTRY", () => L.T("Country"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "MUSICAL", () => L.T("Musicals"), () => L.T("Genres and themes")),
            new PersonalFmMode("SCENE_RCMD", "YINGSHI", () => L.T("Film and TV"), () => L.T("Genres and themes")),
        });

        public static PersonalFmMode Default => All[0];
        public static PersonalFmMode FromKey(string? key) =>
            All.FirstOrDefault(mode => string.Equals(mode.Key, key, StringComparison.Ordinal)) ?? Default;
    }
}
