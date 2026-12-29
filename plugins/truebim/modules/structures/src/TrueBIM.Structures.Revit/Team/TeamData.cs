using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace TrueBIM.Structures.Revit.Team
{
    // Sample complete intervals only. Never count a sleeping workstation, a modal
    // dialog or a gap between projects as if it were time in a specific view.
    internal sealed class Activity
    {
        private long previous = -1;
        private string category;
        private readonly Dictionary<string, long> totals = new Dictionary<string, long>();
        internal int Changes, Syncs;
        internal long Milliseconds { get { return totals.Values.Sum(); } }
        internal IEnumerable<KeyValuePair<string, long>> Breakdown { get { return totals.OrderByDescending(x => x.Value); } }
        internal void Sample(long now, string foregroundCategory)
        {
            long delta = now - previous;
            if (previous >= 0 && delta > 0 && delta <= 15000 && foregroundCategory != null && category == foregroundCategory)
            {
                long old;
                totals.TryGetValue(category, out old);
                totals[category] = old + delta;
            }
            previous = now;
            category = foregroundCategory;
        }

        internal static string Duration(long ms)
        {
            var elapsed = TimeSpan.FromMilliseconds(ms);
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}",
                (long)elapsed.TotalHours, elapsed.Minutes, elapsed.Seconds);
        }
    }

    internal enum EntryKind { Presence, Message, Sync }

    internal sealed class TeamEntry
    {
        internal readonly EntryKind Kind;
        internal readonly DateTime Utc;
        internal readonly string Sender, Body, Key;

        internal TeamEntry(EntryKind kind, DateTime utc, string sender, string text, string key)
        {
            Kind = kind;
            Utc = utc;
            Sender = Clean(sender, 64);
            Body = Clean(text, kind == EntryKind.Presence ? 256 : 1000);
            Key = key;
        }

        // All fields displayed as plain text. No navigation or commands from a room.
        private static string Clean(string value, int limit)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > limit)
                throw new ArgumentException("Введите текст длиной от 1 до " + limit + " символов.");
            var clean = new string(value.Select(c => char.IsControl(c) ||
                char.GetUnicodeCategory(c) == UnicodeCategory.Format ||
                c == '\u2028' || c == '\u2029' ? ' ' : c).ToArray()).Trim();
            if (clean.Length == 0) throw new ArgumentException("Введите видимый текст.");
            return clean;
        }

        internal string Encode()
        {
            return "KR1\t" + (int)Kind + "\t" + Utc.Ticks.ToString(CultureInfo.InvariantCulture)
                + "\t" + Sender + "\t" + Body;
        }

        internal static TeamEntry Decode(string line, string key, DateTime now, bool presence)
        {
            var fields = line.Split('\t');
            long ticks;
            if (fields.Length != 5 || fields[0] != "KR1" || fields[1].Length != 1 ||
                fields[1][0] < '0' || fields[1][0] > '2' ||
                !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out ticks) ||
                ticks < 0 || ticks > DateTime.MaxValue.Ticks) return null;
            var utc = new DateTime(ticks, DateTimeKind.Utc);
            var kind = (EntryKind)(fields[1][0] - '0');
            if (presence != (kind == EntryKind.Presence) || utc - now > TimeSpan.FromSeconds(25) ||
                (presence && now - utc >= TimeSpan.FromSeconds(75))) return null;
            try { return new TeamEntry(kind, utc, fields[3], fields[4], key); }
            catch (ArgumentException) { return null; }
        }
    }

    internal sealed class TeamSnapshot
    {
        internal readonly TeamEntry[] Members, Messages;
        internal readonly bool Truncated;
        internal TeamSnapshot(TeamEntry[] members, TeamEntry[] messages, bool truncated)
        {
            Members = members; Messages = messages; Truncated = truncated;
        }
    }

    // A project-scoped room on an explicitly selected file share. Never execute
    // payloads, follow paths supplied by another user, or deserialize .NET objects.
    // All filesystem operations are called from a background worker.
    internal sealed class TeamRoom
    {
        private readonly string folder, author, session;
        private string ownPresence;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private const int MaxBytes = 8192;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private readonly Dictionary<string, TeamEntry> cache = new Dictionary<string, TeamEntry>();

        internal static string ProjectKey(string identity)
        {
            if (string.IsNullOrWhiteSpace(identity)) throw new ArgumentException("Не определён проект.");
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Utf8.GetBytes(identity))).Replace("-", "").Substring(0, 24);
        }

        internal TeamRoom(string parent, string identity, string author)
        {
            parent = (parent ?? "").Trim();
            if (!((parent.Length >= 3 && char.IsLetter(parent[0]) && parent[1] == ':' && parent[2] == '\\') ||
                (parent.StartsWith(@"\\", StringComparison.Ordinal) && !parent.StartsWith(@"\\?\", StringComparison.Ordinal)
                && !parent.StartsWith(@"\\.\", StringComparison.Ordinal))))
                throw new ArgumentException("Укажите полный путь к существующей папке команды.");
            this.author = new TeamEntry(EntryKind.Message, DateTime.UtcNow, author, "OK", "").Sender;
            folder = Path.Combine(Path.GetFullPath(parent), "KR.Team-" + ProjectKey(identity));
            if (folder.Length + 108 >= 260)
                throw new ArgumentException("Слишком длинный путь. Выберите папку команды ближе к корню диска.");
            session = Guid.NewGuid().ToString("N");
        }

        internal void Connect(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(Path.GetDirectoryName(folder)))
                throw new DirectoryNotFoundException("Папка команды недоступна.");
            Ensure(folder, token);
        }

        private static void Ensure(string dir, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var info = Directory.CreateDirectory(dir);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Перенаправленная папка проекта не поддерживается.");
        }

        private void CheckFolder(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Нет связи с общей папкой.");
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Перенаправленная папка проекта не поддерживается.");
        }

        private string Day(DateTime utc) { return Path.Combine(folder, utc.ToString("yyyyMMdd", Inv)); }
        private string Online(DateTime utc) { return Path.Combine(folder, "online-" + utc.ToString("yyyyMMdd", Inv)); }

        internal void Publish(EntryKind kind, string text, DateTime now, CancellationToken token)
        {
            CheckFolder(token);
            bool presence = kind == EntryKind.Presence;
            string dir = presence ? Online(now) : Day(now);
            string key = (presence ? session + "-" : "") + now.Ticks.ToString("D19", Inv) +
                "-" + Guid.NewGuid().ToString("N");
            string target = Path.Combine(dir, key + ".kr1");
            string temp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
            byte[] bytes = Utf8.GetBytes(new TeamEntry(kind, now, author, text, key).Encode());
            Ensure(dir, token);
            bool created = false;
            try
            {
                token.ThrowIfCancellationRequested();
                using (var writer = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    writer.Write(bytes, 0, bytes.Length);
                }
                token.ThrowIfCancellationRequested();
                File.Move(temp, target);
                created = false;
                if (presence)
                {
                    // This session created the previous record under a random name.
                    // Remove only that exact file, never files found by scanning the share.
                    var old = ownPresence;
                    ownPresence = target;
                    if (old != null)
                        try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
            finally
            {
                if (created)
                    try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private static string[] Names(string dir, int max, ref bool truncated)
        {
            if (!Directory.Exists(dir)) return new string[0];
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Перенаправленная папка проекта не поддерживается.");
            var files = Directory.EnumerateFiles(dir, "*.kr1").Take(max + 1).ToArray();
            if (files.Length > max) truncated = true;
            return files.Take(max).ToArray();
        }

        // Validate the name written by Publish before sorting it into the visible window.
        // A corrupt or unrelated file must not displace a valid message.
        private static bool ValidName(string name, bool presence, out long timestamp)
        {
            timestamp = 0;
            int offset = presence ? 33 : 0;
            Guid ignored;
            return name.Length == offset + 56 && name.EndsWith(".kr1", StringComparison.OrdinalIgnoreCase) &&
                (!presence || (name[32] == '-' && Guid.TryParseExact(name.Substring(0, 32), "N", out ignored))) &&
                name[offset + 19] == '-' && Guid.TryParseExact(name.Substring(offset + 20, 32), "N", out ignored) &&
                long.TryParse(name.Substring(offset, 19), NumberStyles.None, Inv, out timestamp) &&
                timestamp <= DateTime.MaxValue.Ticks;
        }

        private static TeamEntry Read(string path, DateTime now, bool presence)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (input.Length <= 0 || input.Length > MaxBytes) return null;
                    var bytes = new byte[(int)input.Length];
                    for (int p = 0; p < bytes.Length;)
                    {
                        int count = input.Read(bytes, p, bytes.Length - p);
                        if (count == 0) return null;
                        p += count;
                    }
                    return TeamEntry.Decode(Utf8.GetString(bytes), Path.GetFileName(path), now, presence);
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (DecoderFallbackException) { return null; }
        }

        internal TeamSnapshot ReadSnapshot(DateTime now, CancellationToken token)
        {
            CheckFolder(token);
            bool truncated = false;
            var participants = new Dictionary<string, TeamEntry>();
            var live = Names(Online(now), 512, ref truncated);
            if (now.TimeOfDay < TimeSpan.FromSeconds(75))
                live = live.Concat(Names(Online(now.AddDays(-1)), 512, ref truncated)).ToArray();
            foreach (var path in live
                .OrderByDescending(p => p, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(path);
                long timestamp;
                if (!ValidName(name, true, out timestamp) ||
                    timestamp < now.AddSeconds(-75).Ticks) continue;
                var id = name.Substring(0, 32);
                if (participants.ContainsKey(id)) continue;
                var member = Read(path, now, true);
                if (member != null && member.Utc.Ticks == timestamp) participants.Add(id, member);
            }
            var messages = new Dictionary<string, TeamEntry>();
            // Bound I/O on slow shares even when most of the recent files are damaged.
            int remaining = 200;
            for (int day = 0; day < 2 && messages.Count < 100 && remaining > 0; day++)
            {
                var date = now.Date.AddDays(-day);
                var paths = Names(Day(date), 5000, ref truncated);
                foreach (var path in paths.OrderByDescending(p => p, StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    long timestamp;
                    if (!ValidName(Path.GetFileName(path), false, out timestamp) ||
                        new DateTime(timestamp).Date != date) continue;
                    TeamEntry message;
                    if (!cache.TryGetValue(path, out message))
                    {
                        message = Read(path, now, false);
                        remaining--;
                    }
                    if (message != null && message.Utc.Ticks == timestamp) messages[path] = message;
                    if (messages.Count == 100) break;
                    if (remaining == 0) { truncated = true; break; }
                }
            }
            cache.Clear();
            foreach (var pair in messages) cache.Add(pair.Key, pair.Value);
            return new TeamSnapshot(participants.Values.OrderBy(x => x.Sender).ToArray(),
                messages.Values.OrderBy(x => x.Utc).ThenBy(x => x.Key).ToArray(), truncated);
        }
    }
}
