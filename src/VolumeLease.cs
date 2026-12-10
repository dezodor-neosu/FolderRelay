namespace FolderRelay;

internal sealed class VolumeLease : IDisposable
{
    private readonly List<Mutex> held = [];

    public static VolumeLease Acquire(Endpoint left, Endpoint right)
    {
        var lease = new VolumeLease();
        try
        {
            foreach (var volume in new[] { left.Identity[..8], right.Identity[..8] }.Distinct().Order())
            {
                var mutex = new Mutex(false, $"FolderRelay-Volume-{volume}");
                try
                {
                    bool acquired;
                    try { acquired = mutex.WaitOne(0); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired)
                        throw new IOException("Один из томов уже используется другой копией Folder Relay.");
                    lease.held.Add(mutex);
                }
                catch
                {
                    mutex.Dispose();
                    throw;
                }
            }
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var mutex in held)
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
        held.Clear();
    }
}
