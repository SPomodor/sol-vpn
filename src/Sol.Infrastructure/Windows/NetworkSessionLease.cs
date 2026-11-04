namespace Sol.Infrastructure.Windows;

internal static class NetworkSessionLease
{
    // File sharing is process scoped and released by Windows on process death; unlike a
    // named mutex, the lease can be disposed after an await on a different thread.
    public static IDisposable Acquire(string dataDirectory)
    {
        PrivateDirectory.Create(dataDirectory);
        try { return new FileStream(Path.Combine(dataDirectory, "network-session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new InvalidOperationException("Сетевым сеансом SOL управляет другой экземпляр приложения. Отключите его перед подключением.", error); }
    }
}
