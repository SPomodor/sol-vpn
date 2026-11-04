using Sol.Core.Connections;
using Sol.Infrastructure.Windows;

namespace Sol.Foundation.Tests;

public sealed class TcpTimestampTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SOL.Timestamp.Tests", Guid.NewGuid().ToString("N"));
    private sealed class Backend : ITcpTimestampBackend
    {
        public string State = "allowed";
        public Action<string>? BeforeWrite;
        public bool RefuseRestore;
        public int Writes;
        public Task<string> ReadAsync() => Task.FromResult(State);
        public Task SetAsync(string value)
        {
            BeforeWrite?.Invoke(value);Writes++;
            if (RefuseRestore && value != "enabled") throw new IOException("restore failure");
            State = value;return Task.CompletedTask;
        }
    }
    private static ProxyOwner Owner() => new(Guid.NewGuid(), 123, DateTimeOffset.UtcNow);
    [Theory]
    [InlineData("set global timestamps=enabled", "enabled")]
    [InlineData("set global timestamps=allowed", "allowed")]
    [InlineData("set global timestamps=disabled", "disabled")]
    public void ParsesLanguageIndependentDump(string text, string expected) => Assert.Equal(expected, TcpTimestamps.ParseDump(text));
    [Theory]
    [InlineData("unknown")]
    [InlineData("timestamps=enabled\ntimestamps=disabled")]
    public void AmbiguousDumpIsRejected(string text) => Assert.Throws<InvalidOperationException>(() => TcpTimestamps.ParseDump(text));
    [Fact]
    public async Task DurableJournalPrecedesMutationAndOriginalStateIsRestored()
    {
        var backend = new Backend();
        var lease = new TcpTimestamps(_directory, backend, Owner(), _ => false);
        backend.BeforeWrite = _ => Assert.True(lease.NeedsRecovery);
        await lease.EnableAsync();Assert.True(lease.OwnsLease);Assert.Equal("enabled", backend.State);
        await lease.RestoreAsync();Assert.False(lease.NeedsRecovery);Assert.Equal("allowed", backend.State);
    }
    [Fact]
    public async Task AnotherLiveOwnerCannotBeOverwrittenAndDeadOwnerCanBeRecovered()
    {
        var backend = new Backend();
        var original = new TcpTimestamps(_directory, backend, Owner(), _ => false);await original.EnableAsync();
        var other = new TcpTimestamps(_directory, backend, Owner(), _ => true);
        await Assert.ThrowsAsync<InvalidOperationException>(other.EnableAsync);
        await Assert.ThrowsAsync<InvalidOperationException>(other.RestoreAsync);
        Assert.Equal(1, backend.Writes);
        var recovered = new TcpTimestamps(_directory, backend, Owner(), _ => false);await recovered.RestoreAsync();
        Assert.Equal("allowed", backend.State);Assert.False(recovered.NeedsRecovery);
    }
    [Fact]
    public async Task ForeignChangesArePreservedAndFailedRestorationKeepsJournal()
    {
        var backend = new Backend();var lease = new TcpTimestamps(_directory, backend, Owner(), _ => false);
        await lease.EnableAsync();backend.RefuseRestore = true;
        await Assert.ThrowsAsync<IOException>(lease.RestoreAsync);Assert.True(lease.NeedsRecovery);
        backend.State = "disabled";var writes = backend.Writes;
        await lease.RestoreAsync();Assert.Equal(writes, backend.Writes);Assert.False(lease.NeedsRecovery);
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}
