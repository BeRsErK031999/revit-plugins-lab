using System.Text;
using System.Text.Json;
using TrueBIM.App.Modules.ActivityContext;
using Xunit;

namespace TrueBIM.App.Tests.Modules.ActivityContext;

public sealed class ActivityBufferTests : IDisposable
{
    private const string Session = "0123456789abcdef0123456789abcdef";
    private const string Next = "fedcba9876543210fedcba9876543210";
    private const long Start = 1798000000123;
    private readonly string local = Path.Combine(Path.GetTempPath(), "TrueBIM-activity-" + Guid.NewGuid().ToString("N"));
    private readonly ActivityBuffer buffer;
    private long now = Start;

    public ActivityBufferTests() => buffer = new ActivityBuffer(local, () => now);

    private string Root => Path.Combine(local, "TrueBIM", "TTS", "Revit", "v1");
    private string Lease => Path.Combine(Root, "active.json");
    private string Folder(string session = Session) => Path.Combine(Root, session);

    private void Permit(string session = Session, long issued = Start, long expires = Start + 45000)
    {
        Directory.CreateDirectory(Folder(session));
        File.WriteAllText(Lease, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, session, issuedAtMs = issued, expiresAtMs = expires
        }));
    }

    private ActivityEvent Item(string session = Session) => new(session, now, 2024, "change", "commit",
        "FloorPlan", true, true, [new("added", "OST_Walls", 2), new("deleted", null, 1)]);

    [Fact]
    public void NoDesktopDoesNotCreateAnything()
    {
        buffer.Poll();
        Assert.Null(buffer.CurrentSession(now));
        Assert.False(buffer.Offer(Item()));
        Assert.False(Directory.Exists(local));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 45000)]
    [InlineData(-45000, -1)]
    [InlineData(0, 60001)]
    [InlineData(-1, 60000)]
    public void RejectsExpiredFutureAndOverlongLeases(long issued, long expires)
    {
        Permit(issued: Start + issued, expires: Start + expires);
        buffer.Poll();
        Assert.Null(buffer.CurrentSession(now));
        Assert.False(buffer.Offer(Item()));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"schemaVersion\":2,\"session\":\"0123456789abcdef0123456789abcdef\",\"issuedAtMs\":1798000000123,\"expiresAtMs\":1798000045123}")]
    [InlineData("{\"schemaVersion\":1,\"session\":\"0123456789abcdef0123456789abcdef\",\"issuedAtMs\":1798000000123,\"expiresAtMs\":1798000045123,\"extra\":1}")]
    [InlineData("{\"schemaVersion\":1,\"session\":\"0123456789abcdef0123456789abcdef\",\"issuedAtMs\":1798000000123,\"issuedAtMs\":1798000045123}")]
    [InlineData("{\"schemaVersion\":1,\"session\":\"../other\",\"issuedAtMs\":1798000000123,\"expiresAtMs\":1798000045123}")]
    [InlineData("{\"schemaVersion\":1,\"session\":\"0123456789ABCDEF0123456789ABCDEF\",\"issuedAtMs\":1798000000123,\"expiresAtMs\":1798000045123}")]
    public void MalformedReplacementDisablesCollectionAndDropsPending(string invalid)
    {
        Permit();
        buffer.Poll();
        Assert.True(buffer.Offer(Item()));
        File.WriteAllText(Lease, invalid);
        buffer.Poll();
        Assert.Null(buffer.CurrentSession(now));
        Permit();
        buffer.Poll();
        Assert.Empty(Directory.GetFiles(Folder()));
    }

    [Fact]
    public void MissingSessionDirectoryDoesNotRecreateIt()
    {
        Permit();
        Directory.Delete(Folder());
        buffer.Poll();
        Assert.False(buffer.Offer(Item()));
        Assert.False(Directory.Exists(Folder()));
    }

    [Fact]
    public void NeverSpillsBetweenUsersOrReplaysAfterRevocation()
    {
        Permit();
        buffer.Poll();
        Assert.True(buffer.Offer(Item()));
        Permit(Next);
        buffer.Poll();
        Assert.False(buffer.Offer(Item()));
        Assert.True(buffer.Offer(Item(Next)));
        File.Delete(Lease);
        buffer.Poll();
        Permit(Next);
        buffer.Poll();
        Assert.Empty(Directory.GetFiles(Folder()));
        Assert.Empty(Directory.GetFiles(Folder(Next)));
    }

    [Fact]
    public void RevocationWhileSerializingPreventsPublicationAndRemovesTemporaryFile()
    {
        Permit();
        bool revoke = false;
        using var interrupted = new ActivityBuffer(local, () =>
        {
            if (revoke && Directory.EnumerateFiles(Folder(), "*.tmp").Any())
                return Start + 45000;
            return Start;
        });
        interrupted.Poll();
        Assert.True(interrupted.Offer(Item()));
        revoke = true;
        interrupted.Poll();
        Assert.Null(interrupted.CurrentSession(Start));
        Assert.Empty(Directory.GetFiles(Folder()));
    }

    [Fact]
    public void RenewalKeepsOnlyPreviouslyAuthorizedSnapshots()
    {
        Permit();
        buffer.Poll();
        Assert.True(buffer.Offer(Item()));
        now += 1000;
        Permit(issued: now, expires: now + 45000);
        buffer.Poll();
        string file = Assert.Single(Directory.GetFiles(Folder()));
        using var parsed = JsonDocument.Parse(File.ReadAllBytes(file));
        Assert.Equal(Start, parsed.RootElement.GetProperty("atMs").GetInt64());
        Assert.Equal(Session, buffer.CurrentSession(now));
    }

    [Fact]
    public void OversizeLeaseDoesNotEnableCollection()
    {
        Permit();
        File.AppendAllText(Lease, new string(' ', 1024));
        buffer.Poll();
        Assert.Null(buffer.CurrentSession(now));
    }

    [Fact]
    public void ConcurrentPublishersInOneDesktopSessionUseUniqueFiles()
    {
        Permit();
        using var other = new ActivityBuffer(local, () => now);
        buffer.Poll();
        other.Poll();
        for (int i = 0; i < 10; i++)
        {
            Assert.True(buffer.Offer(Item()));
            Assert.True(other.Offer(Item()));
        }
        Parallel.Invoke(buffer.Poll, other.Poll);
        Assert.Equal(20, Directory.GetFiles(Folder(), "*.json").Length);
        Assert.Empty(Directory.GetFiles(Folder(), "*.tmp"));
    }

    [Fact]
    public void RequiresFreshPollEvenWithAnUnexpiredLease()
    {
        Permit(expires: Start + 60000);
        buffer.Poll();
        Assert.Equal(Session, buffer.CurrentSession(Start));
        now += 3000;
        Assert.False(buffer.Offer(Item()));
        buffer.Poll();
        Assert.True(buffer.Offer(Item()));
        now = Start + 60000;
        Assert.False(buffer.Offer(Item()));
        buffer.Poll();
        Assert.Empty(Directory.GetFiles(Folder()));
    }

    [Fact]
    public void AtomicUtf8EventHasOnlyDocumentedFieldsAndNoRawIds()
    {
        Permit();
        buffer.Poll();
        Assert.True(buffer.Offer(Item()));
        Assert.Empty(Directory.GetFiles(Folder()));
        buffer.Poll();
        string file = Assert.Single(Directory.GetFiles(Folder()));
        Assert.Matches(@"^[0-9a-f]{32}\.json$", Path.GetFileName(file));
        byte[] bytes = File.ReadAllBytes(file);
        Assert.Equal((byte)'{', bytes[0]);
        Assert.True(bytes.Length <= 128 * 1024);
        using var parsed = JsonDocument.Parse(bytes);
        var evt = parsed.RootElement;
        Assert.Equal(new[] { "atMs", "changes", "insideSheet", "kind", "operation", "revitYear", "schemaVersion",
            "session", "sheetActive", "viewType" }, evt.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(Session, evt.GetProperty("session").GetString());
        Assert.Equal(Start, evt.GetProperty("atMs").GetInt64());
        Assert.Equal(1, evt.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(2, evt.GetProperty("changes")[0].GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, evt.GetProperty("changes")[1].GetProperty("category").ValueKind);
        Assert.DoesNotContain(local, Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void MemoryAndDiskBackpressureAndShutdownAreBounded()
    {
        Permit();
        buffer.Poll();
        for (int i = 0; i < 256; i++) Assert.True(buffer.Offer(Item()));
        Assert.False(buffer.Offer(Item()));
        for (int i = 0; i < 1024; i++) File.WriteAllText(Path.Combine(Folder(), i + ".json"), "{}");
        buffer.Poll();
        Assert.Equal(1024, Directory.GetFiles(Folder()).Length);
        buffer.Dispose();
        Assert.False(buffer.Offer(Item()));
        Assert.Null(buffer.CurrentSession(now));
    }

    public void Dispose()
    {
        buffer.Dispose();
        if (Directory.Exists(local)) Directory.Delete(local, recursive: true);
    }
}
