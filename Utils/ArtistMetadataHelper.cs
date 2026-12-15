using System;
using System.Collections.Generic;
using System.Linq;
using YTPlayer.Models;

namespace YTPlayer.Utils
{
    /// <summary>
    /// 提供歌手分类及元数据的静态帮助方法。
    /// </summary>
    public static class ArtistMetadataHelper
    {
        private static readonly Dictionary<int, Func<string>> AreaMappings = new Dictionary<int, Func<string>>
        {
            { -1, () => L.T("All regions") },
            { 7, () => L.T("Chinese", "music category") },
            { 96, () => L.T("Western") },
            { 8, () => L.T("Japanese", "music category") },
            { 16, () => L.T("Korean", "music category") },
            { 0, () => L.T("Other") }
        };

        private static readonly Dictionary<int, Func<string>> TypeMappings = new Dictionary<int, Func<string>>
        {
            { -1, () => L.T("All types") },
            { 1, () => L.T("Male artists") },
            { 2, () => L.T("Female artists") },
            { 3, () => L.T("Bands and groups") }
        };

        private static readonly Dictionary<int, (Func<string> DisplayName, string ApiToken)> NewAlbumAreaMappings = new Dictionary<int, (Func<string>, string)>
        {
            { 0, (() => L.T("All regions"), "ALL") },
            { 7, (() => L.T("Chinese", "music category"), "ZH") },
            { 96, (() => L.T("Western"), "EA") },
            { 8, (() => L.T("Japanese", "music category"), "JP") },
            { 16, (() => L.T("Korean", "music category"), "KR") }
        };

        private static readonly Dictionary<int, (Func<string> DisplayName, string ApiToken)> NewAlbumPeriodMappings = new Dictionary<int, (Func<string>, string)>
        {
            { 0, (() => L.T("New albums this week"), "week") },
            { 1, (() => L.T("New albums this month"), "month") }
        };

        /// <summary>
        /// 获取地区分类选项列表。
        /// </summary>
        public static IReadOnlyList<ArtistCategoryOption> GetAreaOptions(bool includeAll = true)
        {
            IEnumerable<KeyValuePair<int, Func<string>>> items = AreaMappings;

            if (!includeAll)
            {
                items = items.Where(kv => kv.Key != -1);
            }

            return items
                .OrderBy(kv => kv.Key == -1 ? int.MinValue : kv.Key)
                .Select(kv => new ArtistCategoryOption { Code = kv.Key, DisplayName = kv.Value() })
                .ToList();
        }

        /// <summary>
        /// 获取歌手类型选项列表。
        /// </summary>
        public static IReadOnlyList<ArtistCategoryOption> GetTypeOptions(bool includeAll = true)
        {
            IEnumerable<KeyValuePair<int, Func<string>>> items = TypeMappings;

            if (!includeAll)
            {
                items = items.Where(kv => kv.Key != -1);
            }

            return items
                .OrderBy(kv => kv.Key == -1 ? int.MinValue : kv.Key)
                .Select(kv => new ArtistCategoryOption { Code = kv.Key, DisplayName = kv.Value() })
                .ToList();
        }

        /// <summary>
        /// 获取新碟地区筛选选项列表。
        /// </summary>
        public static IReadOnlyList<ArtistCategoryOption> GetNewAlbumAreaOptions(bool includeAll = true)
        {
            IEnumerable<KeyValuePair<int, (Func<string> DisplayName, string ApiToken)>> items = NewAlbumAreaMappings;

            if (!includeAll)
            {
                items = items.Where(kv => kv.Key != 0);
            }

            return items
                .Select(kv => new ArtistCategoryOption { Code = kv.Key, DisplayName = kv.Value.DisplayName() })
                .ToList();
        }

        /// <summary>
        /// 获取新碟时间筛选选项列表。
        /// </summary>
        public static IReadOnlyList<ArtistCategoryOption> GetNewAlbumPeriodOptions()
        {
            return NewAlbumPeriodMappings
                .Select(kv => new ArtistCategoryOption { Code = kv.Key, DisplayName = kv.Value.DisplayName() })
                .ToList();
        }

        /// <summary>
        /// 将新碟地区代码转换为接口参数。
        /// </summary>
        public static string ResolveNewAlbumAreaApiToken(int areaCode)
        {
            return NewAlbumAreaMappings.TryGetValue(areaCode, out var mapping) ? mapping.ApiToken : "ALL";
        }

        /// <summary>
        /// 将新碟时间代码转换为内部标识。
        /// </summary>
        public static string ResolveNewAlbumPeriodApiToken(int periodCode)
        {
            return NewAlbumPeriodMappings.TryGetValue(periodCode, out var mapping) ? mapping.ApiToken : "month";
        }
    }
}
