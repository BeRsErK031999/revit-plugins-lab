using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TrueBIM.Structures.Revit.Team;

internal static class TeamChecks
{
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    static int checks;
    static void Check(bool success, string name)
    {
        if (!success) throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
        checks++;
    }

    static void Throws<T>(Action action, string name) where T : Exception
    {
        try { action(); } catch (T) { Check(true, name); return; }
        throw new Exception("FAIL no " + typeof(T).Name + " for " + name);
    }

    static void Chat(string dir)
    {
        var token = CancellationToken.None;
        var now = new DateTime(2026, 8, 24, 0, 0, 10, DateTimeKind.Utc);
        var room = new TeamRoom(dir, "test-model", "A");
        room.Connect(token);
        var root = Path.Combine(dir, "KR.Team-" + TeamRoom.ProjectKey("test-model"));
        var today = Path.Combine(root, now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        room.Publish(EntryKind.Message, "before midnight", now.AddSeconds(-20), token);
        room.Publish(EntryKind.Message, "today", now, token);
        room.Publish(EntryKind.Presence, "visible", now, token);
        var original = Directory.GetFiles(today).Single();
        var originalText = File.ReadAllText(original);
        for (int i = 0; i < 105; i++)
            File.WriteAllText(Path.Combine(today, "zzz" + i + ".kr1"), originalText, Utf8);
        var key = now.AddSeconds(1).Ticks.ToString("D19", CultureInfo.InvariantCulture) + "-";
        Func<string> fresh = () => Path.Combine(today, key + Guid.NewGuid().ToString("N") + ".kr1");
        File.WriteAllBytes(fresh(), new byte[] { 0xff });
        File.WriteAllBytes(fresh(), new byte[8193]);
        File.WriteAllText(fresh(), originalText, Utf8);
        using (File.Open(fresh(), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            var snapshot = room.ReadSnapshot(now, token);
            Check(snapshot.Messages.Select(x => x.Body).SequenceEqual(new[] { "before midnight", "today" }),
                "mixed malformed records cannot displace messages across midnight");
            Check(snapshot.Members.Length == 1, "live participant");
        }
        Check(room.ReadSnapshot(now.AddSeconds(75), token).Members.Length == 0, "presence expires at 75 seconds");
        var before = Directory.GetFiles(today).Length;
        Throws<OperationCanceledException>(() => room.Publish(EntryKind.Message, "cancel", now, new CancellationToken(true)),
            "cancelled write");
        Throws<ArgumentException>(() => room.Publish(EntryKind.Message, "\u202e\t", now, token), "invisible text");
        Check(Directory.GetFiles(today).Length == before && File.ReadAllText(original) == originalText,
            "cancelled and invalid writes preserve all input files");
        Throws<DirectoryNotFoundException>(() => new TeamRoom(Path.Combine(dir, "missing"), "test", "B").Connect(token),
            "missing room parent");
        Throws<ArgumentException>(() => new TeamRoom("relative", "test", "A"), "relative room rejected");
        Check(TeamEntry.Decode("KR1\t1\t" + DateTime.MaxValue.Ticks + "\tA\tx", "", DateTime.MaxValue, false) != null,
            "maximum timestamp does not overflow");
    }

    static void Log(string dir)
    {
        string file = Path.Combine(dir, "synthetic.log");
        Check(TeamLog.ReadTail(file) == "Пока нет записей." && !File.Exists(file), "missing log is not created");
        File.WriteAllBytes(file, new byte[0]);
        Check(TeamLog.ReadTail(file) == "Пока нет записей.", "empty log");
        File.WriteAllText(file, "КР — тест\r\n", new UTF8Encoding(true));
        Check(TeamLog.ReadTail(file) == "КР — тест\r\n", "UTF-8 BOM and Cyrillic");
        var exact = "first\n" + new string('x', 131072 - 6 - 6) + "\nlast\n";
        var body = "older\r\n" + exact;
        File.WriteAllText(file, body, Utf8);
        Check(TeamLog.ReadTail(file) == exact, "first complete line at exact 128 KiB boundary");
        Check(File.ReadAllText(file, Utf8) == body, "log input unchanged");
        File.WriteAllText(file, new string('я', 70000) + "\nпоследняя\n", Utf8);
        Check(TeamLog.ReadTail(file) == "последняя\n", "partial UTF-8 line excluded");
        File.WriteAllText(file, new string('z', 131074), Utf8);
        Check(TeamLog.ReadTail(file).Contains("128"), "oversized single line");
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Throws<IOException>(() => TeamLog.ReadTail(file), "locked log");
        Check(TeamLog.InspectRelease(dir) == "проверьте TrueBIM.Structures.Core", "missing release library");
        File.WriteAllBytes(Path.Combine(dir, "TrueBIM.Structures.Core.dll"), new byte[] { 1, 2, 3 });
        Check(TeamLog.InspectRelease(dir).StartsWith("ошибка чтения ", StringComparison.Ordinal), "corrupted library");
    }

    public static void Main()
    {
        string temp = Path.GetFullPath(Path.GetTempPath());
        if (temp.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(temp)).DriveType != DriveType.Fixed)
            throw new InvalidOperationException("Tests require a local TEMP folder.");
        string name = "krqa-" + Guid.NewGuid().ToString("N");
        string dir = Path.Combine(temp, name);
        if (Directory.Exists(dir)) throw new IOException("Unexpected pre-existing test folder.");
        Directory.CreateDirectory(dir);
        try
        {
            TrueBIM.Structures.Slabs.Tests.TeamTests.Run();
            Check(true, "existing TeamTests including two simulated users, isolation, limits and cancellation");
            Chat(dir);
            Log(dir);
            Console.WriteLine("TEAM PASS " + checks);
        }
        finally
        {
            if (Path.GetFullPath(dir) == Path.Combine(temp, name) &&
                (File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0) Directory.Delete(dir, true);
        }
    }
}
