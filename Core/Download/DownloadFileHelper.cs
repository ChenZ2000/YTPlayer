using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using YTPlayer.Models.Download;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using YTPlayer.Models;

namespace YTPlayer.Core.Download
{
    /// <summary>
    /// 下载文件辅助工具类
    /// 提供文件名合法化、路径检查、冲突检测等功能
    /// </summary>
    public static class DownloadFileHelper
    {
        /// <summary>
        /// Windows 文件名最大长度限制（保留扩展名空间）
        /// </summary>
        private const int MAX_FILENAME_LENGTH = 250;

        /// <summary>
        /// Windows 路径最大长度限制
        /// </summary>
        private const int MAX_PATH_LENGTH = 260;

        /// <summary>
        /// 非法文件名字符（Windows）
        /// </summary>
        private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

        /// <summary>
        /// 非法路径字符（Windows）
        /// </summary>
        private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars();

        /// <summary>
        /// 将歌曲名和歌手名组合成安全的文件名（不含扩展名）
        /// </summary>
        /// <param name="songName">歌曲名</param>
        /// <param name="artistName">歌手名</param>
        /// <param name="trackNumber">曲目编号（可选，用于歌单批量下载）</param>
        /// <param name="isTrial">是否为试听版本（默认false）</param>
        /// <param name="maxLength">最大长度限制（可选，动态计算以避免路径过长）</param>
        /// <returns>安全的文件名（不含扩展名）</returns>
        public static string CreateSafeFileName(string songName, string artistName, int? trackNumber = null, bool isTrial = false, int? maxLength = null) =>
            FormatName(new SongInfo { Name = songName, Artist = artistName, IsTrial = isTrial }, null, trackNumber, maxLength ?? MAX_FILENAME_LENGTH);

        internal static string FormatName(SongInfo song, IEnumerable<DownloadNamePart>? parts, int? trackNumber = null,
            int maxLength = MAX_FILENAME_LENGTH)
        {
            ArgumentNullException.ThrowIfNull(song);
            string title = string.IsNullOrWhiteSpace(song.Name) ? L.T("Unknown song") : song.Name.Trim();
            string trialMarker = song.IsTrial ? ReplaceInvalidChars(L.T(" (preview)"), "_").TrimEnd(' ', '.') : string.Empty;
            string suffix = trialMarker;
            string year = Regex.Match(song.PublishTime ?? string.Empty, @"^\d{4}").Value;
            var pieces = new List<string>();
            string prefix = string.Empty;
            foreach (var part in DownloadNamePart.Normalize(parts).Where(p => p.Enabled))
            {
                string value = part.Key switch
                {
                    "track" => trackNumber?.ToString("D2", CultureInfo.InvariantCulture) ?? string.Empty,
                    "title" => title,
                    "artist" => string.IsNullOrWhiteSpace(song.Artist) ? L.T("Unknown artist", "file name") : song.Artist,
                    "album" => song.Album,
                    "year" => year,
                    "id" => song.Id,
                    _ => string.Empty
                };
                if (string.IsNullOrWhiteSpace(value)) continue;
                if (part.Key == "track" && pieces.Count == 0) prefix = value + ". ";
                else
                {
                    pieces.Add(value.Trim() + (part.Key == "title" ? suffix : string.Empty));
                    if (part.Key == "title") suffix = string.Empty;
                }
            }
            if (pieces.Count == 0) pieces.Add(title);
            string name = prefix + string.Join(" - ", pieces) + suffix;
            if (trialMarker.Length > 0 && name.Length > maxLength && !name.Substring(0, Math.Max(0, maxLength - 1)).Contains(trialMarker))
                return SanitizeComponent(name.Replace(trialMarker, string.Empty), maxLength - trialMarker.Length) + trialMarker;
            return SanitizeComponent(name, maxLength);
        }

        private static string SanitizeComponent(string value, int limit)
        {
            if (limit < 1) throw new PathTooLongException(L.T("Download folder path too long. Select a shorter path."));
            string name = ReplaceInvalidChars(value, "_").Trim().TrimEnd('.', ' ');
            if (name.Length == 0 || (limit == 1 && name.Length > 1)) return "_";
            if (name.Length > limit)
            {
                // Keep emoji, surrogate pairs and combining marks intact.
                int budget = limit - 1;
                int cut = StringInfo.ParseCombiningCharacters(name).Last(i => i <= budget);
                name = name.Substring(0, cut).TrimEnd('.', ' ') + "…";
            }
            if (Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])\s*(\.|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                name = "_" + (name.Length == limit ? name.Substring(1) : name);
            }
            return name;
        }

        /// <summary>
        /// 创建安全的目录名（用于歌单/专辑批量下载）
        /// </summary>
        /// <param name="playlistName">歌单/专辑名</param>
        /// <param name="artistName">歌手名（可选）</param>
        /// <returns>安全的目录名</returns>
        public static string CreateSafeDirName(string playlistName, string? artistName = null)
        {
            if (string.IsNullOrWhiteSpace(playlistName))
            {
                playlistName = L.T("Unknown playlist");
            }

            // 构建目录名
            string dirName = string.IsNullOrWhiteSpace(artistName)
                ? playlistName
                : $"{playlistName} - {artistName}";

            // 替换非法字符
            return SanitizeComponent(dirName, MAX_FILENAME_LENGTH);
        }

        /// <summary>
        /// 根据音质级别获取文件扩展名
        /// </summary>
        /// <param name="quality">音质级别</param>
        /// <returns>文件扩展名（带点，如 ".flac"）</returns>
        public static string GetFileExtension(QualityLevel quality)
        {
            switch (quality)
            {
                case QualityLevel.Lossless:  // 无损
                case QualityLevel.HiRes:     // 超清
                case QualityLevel.Master:    // 超清母带
                    return ".flac";

                case QualityLevel.Standard:  // 标准
                case QualityLevel.High:      // 极高
                case QualityLevel.SurroundHD:  // 高清环绕声
                case QualityLevel.Dolby:     // 沉浸环绕声
                default:
                    return ".mp3";
            }
        }

        /// <summary>
        /// 构建完整的下载文件路径（动态计算文件名长度以避免路径过长）
        /// ⭐ 支持多级子目录路径（如 "分类名/子分类名/歌单名"）
        /// </summary>
        /// <param name="downloadDirectory">下载根目录</param>
        /// <param name="song">歌曲信息</param>
        /// <param name="quality">音质级别</param>
        /// <param name="trackNumber">曲目编号（可选）</param>
        /// <param name="subDirectory">子目录（可选，用于批量下载，支持多级路径如 "分类/子分类/歌单"）</param>
        /// <returns>完整的文件路径</returns>
        public static string BuildFilePath(string downloadDirectory, SongInfo song, QualityLevel quality,
            int? trackNumber = null, string? subDirectory = null, IEnumerable<DownloadNamePart>? parts = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(downloadDirectory);
            if (!string.IsNullOrWhiteSpace(subDirectory))
            {
                foreach (string segment in subDirectory.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                             StringSplitOptions.RemoveEmptyEntries))
                    downloadDirectory = Path.Combine(downloadDirectory, CreateSafeDirName(segment));
            }
            return BuildBasePath(downloadDirectory, song, parts, trackNumber) + GetFileExtension(quality);
        }

        public static string BuildLyricFilePath(string downloadDirectory, SongInfo song, IEnumerable<DownloadNamePart>? parts = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(downloadDirectory);
            EnsureDirectoryExists(downloadDirectory);
            return BuildBasePath(downloadDirectory, song, parts, null) + ".lrc";
        }

        private static string BuildBasePath(string directory, SongInfo song, IEnumerable<DownloadNamePart>? parts, int? track)
        {
            // Use the same budget for all extensions so an LRC and its audio
            // have identical stems even for very long names.
            int available = MAX_PATH_LENGTH - Path.GetFullPath(directory).Length - 2;
            if (available < "yt-0123456789ABCDEF.downloading".Length)
                throw new PathTooLongException(L.T("Download folder path too long. Select a shorter path."));
            int limit = Math.Min(MAX_FILENAME_LENGTH, available - ".flac".Length - 20);
            return Path.Combine(directory, FormatName(song, parts, track, limit));
        }

        internal static string AvailablePath(string path, ISet<string>? reserved = null)
        {
            string candidate = path;
            for (int count = 1; HasConflict(candidate) || reserved?.Contains(candidate) == true; count++)
                candidate = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty,
                    $"{Path.GetFileNameWithoutExtension(path)} ({count}){Path.GetExtension(path)}");
            return candidate;
        }

        /// <summary>
        /// 检查文件或目录是否存在冲突
        /// </summary>
        /// <param name="path">文件或目录路径</param>
        /// <returns>是否存在冲突</returns>
        public static bool HasConflict(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            return File.Exists(path) || Directory.Exists(path);
        }

        /// <summary>
        /// 检查目录是否存在，不存在则创建
        /// </summary>
        /// <param name="directoryPath">目录路径</param>
        public static void EnsureDirectoryExists(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath))
            {
                throw new ArgumentException(L.T("The folder path cannot be empty"), nameof(directoryPath));
            }

            try
            {
                if (!Directory.Exists(directoryPath))
                {
                    Directory.CreateDirectory(directoryPath);
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(L.F($"Could not create the folder. {directoryPath}"), ex);
            }
        }

        /// <summary>
        /// 获取临时下载文件路径
        /// </summary>
        /// <param name="finalPath">最终文件路径</param>
        /// <returns>临时文件路径</returns>
        public static string GetTempFilePath(string finalPath, string? contentKey = null)
        {
            if (string.IsNullOrWhiteSpace(finalPath))
            {
                throw new ArgumentException(L.T("The file path cannot be empty"), nameof(finalPath));
            }

            if (contentKey == null) return finalPath + ".downloading";
            // A custom name such as the album alone cannot identify a partial
            // download. Only resume data for this track, quality and filename.
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFileName(finalPath) + "\n" + contentKey));
            return Path.Combine(Path.GetDirectoryName(finalPath) ?? string.Empty, "yt-" + Convert.ToHexString(hash, 0, 8) + ".downloading");
        }

        /// <summary>
        /// 删除临时文件（如果存在）
        /// </summary>
        /// <param name="tempFilePath">临时文件路径</param>
        public static void DeleteTempFileIfExists(string tempFilePath)
        {
            try
            {
                if (File.Exists(tempFilePath))
                {
                    File.Delete(tempFilePath);
                }
            }
            catch
            {
                // 忽略删除失败
            }
        }

        /// <summary>
        /// 将临时文件重命名为最终文件
        /// </summary>
        /// <param name="tempFilePath">临时文件路径</param>
        /// <param name="finalPath">最终文件路径</param>
        public static string RenameTempFile(string tempFilePath, string finalPath)
        {
            // Another process may have finished a same-named download after
            // queueing. Move without overwrite and retry only actual collisions.
            while (true)
            {
                string path = AvailablePath(finalPath);
                try
                {
                    File.Move(tempFilePath, path);
                    return path;
                }
                catch (IOException) when (File.Exists(tempFilePath) && HasConflict(path)) { }
            }
        }

        /// <summary>
        /// 格式化文件大小显示
        /// </summary>
        /// <param name="bytes">字节数</param>
        /// <returns>格式化的大小字符串</returns>
        public static string FormatFileSize(long bytes)
        {
            if (bytes < 1024)
                return $"{bytes} B";
            if (bytes < 1024 * 1024)
                return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024 * 1024 * 1024)
                return $"{bytes / 1024.0 / 1024.0:F2} MB";
            return $"{bytes / 1024.0 / 1024.0 / 1024.0:F2} GB";
        }

        /// <summary>
        /// 替换字符串中的非法字符
        /// </summary>
        /// <param name="input">输入字符串</param>
        /// <param name="replacement">替换字符</param>
        /// <returns>替换后的字符串</returns>
        private static string ReplaceInvalidChars(string input, string replacement)
        {
            if (string.IsNullOrEmpty(input))
            {
                return input;
            }

            // 使用 StringBuilder 提高性能
            var sb = new StringBuilder(input);
            foreach (char c in InvalidFileNameChars)
            {
                sb.Replace(c.ToString(), replacement);
            }

            // 额外替换一些容易引起问题的字符
            sb.Replace(":", replacement);
            sb.Replace("*", replacement);
            sb.Replace("?", replacement);
            sb.Replace("\"", replacement);
            sb.Replace("<", replacement);
            sb.Replace(">", replacement);
            sb.Replace("|", replacement);

            return sb.ToString();
        }

        /// <summary>
        /// 验证文件路径是否合法
        /// </summary>
        /// <param name="path">文件路径</param>
        /// <returns>是否合法</returns>
        public static bool IsValidPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            try
            {
                // 尝试获取完整路径
                Path.GetFullPath(path);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
