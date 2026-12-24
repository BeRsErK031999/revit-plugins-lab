using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Revit.Team;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class TeamTests
    {
        private static void Check(bool success, string reason)
        {
            if (!success) throw new Exception("Team: " + reason);
        }

        internal static void Run()
        {
            var sample = new Activity { Changes = 0, Syncs = 0 };
            sample.Sample(0, "Plan");
            sample.Sample(3000, "Plan");
            sample.Sample(3500, null);
            sample.Sample(7300, "Sheet");
            sample.Sample(17300, "Sheet");
            sample.Sample(47000, "Sheet");
            Check(sample.Milliseconds == 13000 && sample.Breakdown.First().Key == "Sheet", "ignore gaps");
            Check(Activity.Duration(90061000) == "25:01:01", "duration does not wrap at midnight");
            var now = new DateTime(2026, 12, 31, 23, 59, 50, DateTimeKind.Utc);
            Check(TeamEntry.Decode("KR1\t1\t-1\tx\ty", "", now, false) == null, "reject negative ticks");
            Check(TeamEntry.Decode("KR1\t3\t12\tx\ty", "", now, false) == null, "reject unknown events");
            Check(TeamEntry.Decode("KR1\t1\t" + now.AddMinutes(2).Ticks + "\tx\ty", "", now, false) == null,
                "reject future entries");

            var dir = Path.Combine(Path.GetTempPath(), "kr-team-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var room = new TeamRoom(dir, "Project A", "Автор");
                var other = new TeamRoom(dir, "Project B", "Автор");
                var colleague = new TeamRoom(dir, "Project A", "Коллега");
                var token = CancellationToken.None;
                bool rejected = false;
                try { room.Connect(new CancellationToken(true)); }
                catch (OperationCanceledException) { rejected = true; }
                Check(rejected && !Directory.EnumerateFileSystemEntries(dir).Any(), "cancel before writing");
                room.Connect(token);
                colleague.Connect(token);
                other.Connect(token);
                room.Publish(EntryKind.Presence, "План 1", now, token);
                room.Publish(EntryKind.Presence, "План 2", now, token);
                colleague.Publish(EntryKind.Presence, "Лист", now, token);
                room.Publish(EntryKind.Message, "Плита\t1\nготова", now, token);
                colleague.Publish(EntryKind.Sync, "Запрос", now.AddSeconds(1), token);
                var folder = Path.Combine(dir, "KR.Team-" + TeamRoom.ProjectKey("Project A"),
                    now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
                File.WriteAllBytes(Path.Combine(folder, "malformed.kr1"), new byte[] { 255, 255 });
                File.WriteAllBytes(Path.Combine(folder, "huge.kr1"), new byte[9000]);
                room.Publish(EntryKind.Presence, "Разрез", now.AddSeconds(12), token);
                var view = room.ReadSnapshot(now.AddSeconds(15), token);
                Check(view.Members.Length == 2 && view.Members.Any(x => x.Body == "Разрез"), "hour rollover");
                Check(view.Messages.Length == 2 && view.Messages[0].Body == "Плита 1 готова" &&
                    view.Messages[1].Kind == EntryKind.Sync, "chat order, encoding, safety");
                Check(other.ReadSnapshot(now.AddSeconds(20), token).Messages.Length == 0, "room isolation");
                Check(room.ReadSnapshot(now.AddSeconds(110), token).Members.Length == 0, "presence expiration");
                bool tooLong = false;
                try { room.Publish(EntryKind.Message, new string('a', 1001), now, token); }
                catch (ArgumentException) { tooLong = true; }
                Check(tooLong, "message bound");
                for (int i = 0; i < 105; i++)
                    room.Publish(EntryKind.Message, "Test " + i, now.AddSeconds(25 + i), token);
                var next = colleague.ReadSnapshot(now.AddMinutes(5), token);
                Check(next.Messages.Length == 100 && next.Messages[99].Body == "Test 104", "chat window");
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
