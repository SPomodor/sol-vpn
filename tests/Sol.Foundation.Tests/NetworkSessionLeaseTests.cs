using Sol.Infrastructure.Windows;

namespace Sol.Foundation.Tests;

public sealed class NetworkSessionLeaseTests
{
    [Fact]
    public async Task OnlyOneInstanceCanOwnNetworkSessionAndLeaseCanBeReleasedAfterAwait()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SOL.Session.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var first = NetworkSessionLease.Acquire(directory);
            try { Assert.Throws<InvalidOperationException>(() => NetworkSessionLease.Acquire(directory)); }
            finally { await Task.Run(first.Dispose); }
            using var second = NetworkSessionLease.Acquire(directory);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
