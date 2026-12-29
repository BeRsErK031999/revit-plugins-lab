using System.IO;
using System.Text.Json;

namespace TrueBIM.App.Modules.ActivityContext;

// A single background timer owns all file I/O. The Revit thread only checks a recent
// lease in memory and offers immutable snapshots to a bounded, best-effort queue.
internal sealed class ActivityBuffer : IDisposable
{
    private sealed record Permission(string Session, long IssuedAtMs, long ExpiresAtMs, long CheckedAtMs);

    private readonly string local;
    private readonly string root;
    private readonly Func<long> clock;
    private readonly Queue<ActivityEvent> pending = new();
    private volatile Permission? permission;
    private volatile bool stopped;
    private int polling;
    private System.Threading.Timer? timer;

    internal ActivityBuffer(string local, Func<long> clock)
    {
        this.local = local;
        root = Path.Combine(local, "TrueBIM", "TTS", "Revit", "v1");
        this.clock = clock;
    }

    internal void Start() => timer = new System.Threading.Timer(_ => Poll(), null, 0, 1000);

    internal string? CurrentSession(long now)
    {
        Permission? active = permission;
        return !stopped && active is not null && active.IssuedAtMs <= now && now < active.ExpiresAtMs
            && now >= active.CheckedAtMs && now - active.CheckedAtMs <= 2500
            ? active.Session : null;
    }

    internal bool Offer(ActivityEvent item)
    {
        lock (pending)
        {
            if (pending.Count >= 256 || CurrentSession(clock()) != item.Session) return false;
            pending.Enqueue(item);
            return true;
        }
    }

    internal void Poll()
    {
        if (stopped || Interlocked.Exchange(ref polling, 1) != 0) return;
        try
        {
            Permission? active = ReadPermission();
            lock (pending)
            {
                if (stopped) return;
                if (permission?.Session != active?.Session) pending.Clear();
                permission = active;
                if (active is null || pending.Count == 0) return;
            }

            string folder = Path.Combine(root, active.Session);
            int room = 1024 - Directory.EnumerateFiles(folder).Take(1024).Count();
            for (int i = 0; i < Math.Min(room, 64); i++)
            {
                ActivityEvent item;
                lock (pending)
                {
                    if (stopped || pending.Count == 0) return;
                    item = pending.Dequeue();
                }
                if (item.Session != active.Session) continue;
                if (!TryPublish(folder, item))
                {
                    Disable();
                    break;
                }
            }
        }
        catch (Exception)
        {
            // An inaccessible, missing or malformed lease cannot enable collection.
            // No host dialogs or logs containing local paths, even when disk I/O fails.
            Disable();
        }
        finally
        {
            Interlocked.Exchange(ref polling, 0);
        }
    }

    private bool TryPublish(string folder, ActivityEvent item)
    {
        byte[] bytes = item.Serialize();
        if (stopped || bytes.Length > 128 * 1024 || ReadPermission()?.Session != item.Session) return false;
        string stem = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        string temporary = stem + ".tmp";
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) stream.Write(bytes, 0, bytes.Length);
            if (stopped || ReadPermission()?.Session != item.Session) return false;
            File.Move(temporary, stem + ".json");
            return true;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private Permission? ReadPermission()
    {
        // Only the Desktop-created tree may be used. Do not follow junctions out of it.
        if (local.Length < 3 || local[1] != ':' || !Path.IsPathRooted(local)
            || new DriveInfo(local.Substring(0, 3)).DriveType != DriveType.Fixed
            || !Directory.Exists(local) || IsLink(local))
            return null;
        string current = local;
        foreach (string segment in new[] { "TrueBIM", "TTS", "Revit", "v1" })
        {
            current = Path.Combine(current, segment);
            if (!Directory.Exists(current) || IsLink(current)) return null;
        }

        string path = Path.Combine(root, "active.json");
        if (!File.Exists(path) || IsLink(path)) return null;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length is <= 0 or > 1024) return null;
        using var json = JsonDocument.Parse(file, new JsonDocumentOptions { MaxDepth = 2 });
        JsonElement value = json.RootElement;
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 4
            || value.GetProperty("schemaVersion").GetInt32() != 1) return null;

        string? session = value.GetProperty("session").GetString();
        if (session is null || session.Length != 32 || session.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            return null;

        long issued = value.GetProperty("issuedAtMs").GetInt64();
        long expires = value.GetProperty("expiresAtMs").GetInt64();
        long now = clock();
        if (issued <= 0 || issued > now || expires <= now || expires - issued > 60000) return null;
        string folder = Path.Combine(root, session);
        return Directory.Exists(folder) && !IsLink(folder) ? new Permission(session, issued, expires, now) : null;
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    public void Dispose()
    {
        stopped = true;
        timer?.Dispose();
        Disable();
    }

    private void Disable()
    {
        permission = null;
        lock (pending) pending.Clear();
    }
}
