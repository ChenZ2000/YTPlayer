using System;
using System.Collections.Generic;
using System.Linq;

namespace YTPlayer.Core
{
    /// <summary>
    /// 当歌曲属于付费数字专辑且当前账号未购买时抛出的异常。
    /// </summary>
    public sealed class PaidAlbumNotPurchasedException : Exception
    {
        private static string DefaultMessage => L.T("This song belongs to a paid digital album. Purchase the album to play it.");

        public PaidAlbumNotPurchasedException(IEnumerable<string>? songIds = null, string? message = null, Exception? innerException = null)
            : base(string.IsNullOrWhiteSpace(message) ? DefaultMessage : message, innerException)
        {
            SongIds = (songIds ?? Array.Empty<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }

        /// <summary>
        /// 需要购买的歌曲ID列表
        /// </summary>
        public IReadOnlyList<string> SongIds { get; }
    }
}
