using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace YTPlayer.Core
{
    /// <summary>
    /// Serialize short, synchronous read/modify/replace operations. Take the
    /// installation lock first, then the shared data directory lock if needed.
    /// Never keep the lock across awaits, network calls or user interaction.
    /// </summary>
    internal sealed class StorageTransaction : IDisposable
    {
        private readonly Stack<Mutex> _locks = new Stack<Mutex>();

        private StorageTransaction() { }

        internal static StorageTransaction Enter(bool migrating = false)
        {
            var transaction = new StorageTransaction();
            try
            {
                string root = ApplicationStorage.PortableDataDirectory;
                transaction.Acquire(root);
                // Another copy may have migrated since we last read the pointer.
                ApplicationStorage.RefreshMode();
                string data = ApplicationStorage.CurrentDataDirectory;
                if (!StringComparer.OrdinalIgnoreCase.Equals(root, data)) transaction.Acquire(data);
                if (migrating && !StringComparer.OrdinalIgnoreCase.Equals(data, ApplicationStorage.CurrentUserDataDirectory))
                    transaction.Acquire(ApplicationStorage.CurrentUserDataDirectory);
                return transaction;
            }
            catch
            {
                transaction.Dispose();
                throw;
            }
        }

        private void Acquire(string directory)
        {
            string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)).ToUpperInvariant();
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
            var mutex = new Mutex(false, @"Global\YTPlayer.Storage." + key);
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
                    throw new IOException(L.T("Another instance is saving settings. Try again shortly."));
            }
            catch (AbandonedMutexException)
            {
                // The previous writer exited. We own the mutex now, and only
                // the last complete file is visible under the destination name.
            }
            catch
            {
                mutex.Dispose();
                throw;
            }
            _locks.Push(mutex);
        }

        public void Dispose()
        {
            while (_locks.TryPop(out Mutex? mutex))
            {
                mutex.ReleaseMutex();
                mutex.Dispose();
            }
        }

        internal static JObject ReadObject(string file)
        {
            using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var text = new StreamReader(stream, Encoding.UTF8);
            using var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None };
            var value = JObject.Load(reader);
            while (reader.Read())
                if (reader.TokenType != JsonToken.Comment)
                    throw new JsonReaderException(L.T("The settings file contains extra data."));
            return value;
        }

        // A failed backup must abort recovery, never destroy the original.
        internal static void BackupCorruptedFile(string path)
        {
            string directory = Path.GetDirectoryName(path)!;
            if (Path.TrimEndingDirectorySeparator(directory).Equals(
                Path.TrimEndingDirectorySeparator(ApplicationStorage.PortableDataDirectory), StringComparison.OrdinalIgnoreCase))
            {
                directory = Utils.PathHelper.LibsDirectory;
                Directory.CreateDirectory(directory);
            }
            string copy = Path.Combine(directory,
                $"{Path.GetFileNameWithoutExtension(path)}.corrupted.{DateTime.UtcNow:yyyyMMddHHmmss}.{Guid.NewGuid():N}.json");
            File.Copy(path, copy, overwrite: false);
        }

        internal static void WriteJson(string path, JObject value) =>
            WriteBytes(path, Encoding.UTF8.GetBytes(value.ToString(Formatting.Indented)));

        internal static void WriteBytes(string path, byte[] bytes)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }
                // Briefly tolerate a reader (e.g. the launcher) that did not
                // grant delete sharing. Never fall back to truncating the file.
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        // On Windows ReplaceFile can momentarily hide the destination
                        // from readers that did not participate in the transaction.
                        // A same-directory rename with replacement is one operation.
                        File.Move(temp, path, overwrite: true);
                        return;
                    }
                    catch (Exception ex) when (attempt < 4 &&
                    (ex is UnauthorizedAccessException || (ex is IOException && (ex.HResult & 0xffff) is 32 or 33)))
                    {
                        if (TryRenameWhileOpen(temp, path)) return;
                    Thread.Sleep(15 << attempt);
                    }
                }
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        // Even a reader sharing DELETE may keep MoveFileEx from replacing an
        // open file. NTFS supports rename with POSIX semantics on Windows 10
        // and later: existing readers finish on their snapshot, new readers
        // see the replacement. Unsupported filesystems use the bounded retry.
        private static bool TryRenameWhileOpen(string source, string target)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393)) return false;
            const uint deleteAccess = 0x00010000;
            const uint renameReplaceIfExists = 1, renamePosixSemantics = 2;
            const int fileRenameInfoEx = 22;
            using SafeFileHandle handle = CreateFileW(source, deleteAccess,
                FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
            if (handle.IsInvalid) return false;

            // FILE_RENAME_INFO: DWORD flags, aligned null HANDLE, DWORD byte
            // count, then the full UTF-16 name (without a trailing null).
            int lengthOffset = 2 * IntPtr.Size;
            var name = Encoding.Unicode.GetBytes(Path.GetFullPath(target));
            var buffer = new byte[lengthOffset + sizeof(int) + name.Length + sizeof(char)];
            BitConverter.TryWriteBytes(buffer, renameReplaceIfExists | renamePosixSemantics);
            BitConverter.TryWriteBytes(buffer.AsSpan(lengthOffset), name.Length);
            name.CopyTo(buffer, lengthOffset + sizeof(int));
            return SetFileInformationByHandle(handle, fileRenameInfoEx, buffer, buffer.Length);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare sharing,
            IntPtr security, FileMode creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll")]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type,
            [In] byte[] buffer, int size);

        // Merge only fields changed by this owner since *its own* last load/save.
        // A local snapshot must never be replaced with a different window's state.
        internal static JObject Merge(JObject disk, JObject? baseline, JObject current, params string[] groups)
        {
            var merged = (JObject)disk.DeepClone();
            var changed = new HashSet<string>(current.Properties()
                .Where(p => !JToken.DeepEquals(p.Value, baseline?[p.Name])).Select(p => p.Name), StringComparer.Ordinal);
            foreach (string prefix in groups)
            {
                if (changed.Any(name => name.StartsWith(prefix, StringComparison.Ordinal)))
                    changed.UnionWith(current.Properties().Select(p => p.Name).Where(name => name.StartsWith(prefix, StringComparison.Ordinal)));
            }
            foreach (string name in changed)
            {
                var existing = merged.Property(name, StringComparison.OrdinalIgnoreCase);
                if (existing != null && existing.Name != name) existing.Remove();
                merged[name] = current[name];
            }
            return merged;
        }
    }
}
