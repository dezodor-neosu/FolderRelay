namespace FolderRelay;

internal sealed class Automation(Job job, bool firstRun) : IDisposable
{
    private FileSystemWatcher[] watchers = [];
    private (Endpoint Left, Endpoint Right)? endpoints;
    private bool pendingStartup = firstRun && job.Trigger == Trigger.Startup;
    private bool pendingConnection;
    private long changeDue;
    private int watcherError;
    public Job Job { get; } = job;
    public DateTime LastRun { get; private set; } = DateTime.UtcNow;
    public bool ShouldRun
    {
        get
        {
            if (endpoints is null)
                return false;
            var now = DateTime.UtcNow;
            var deadline = Interlocked.Read(ref changeDue);
            return Job.Trigger switch
            {
                Trigger.Startup => pendingStartup,
                Trigger.Connection => pendingConnection,
                Trigger.Interval => now >= LastRun.AddMinutes(Math.Clamp(Job.Interval, 1, 10080)),
                Trigger.OnChange => deadline != 0 && now.Ticks >= deadline,
                _ => false
            };
        }
    }

    public void Begin()
    {
        LastRun = DateTime.UtcNow;
        pendingStartup = pendingConnection = false;
        Interlocked.Exchange(ref changeDue, 0);
    }

    public void Poll(Engine engine, string data)
    {
        (Endpoint Left, Endpoint Right)? current;
        try { current = engine.Endpoints(Job); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { current = null; }

        if (current == endpoints && Interlocked.Exchange(ref watcherError, 0) == 0)
            return;

        Dispose();
        endpoints = current;
        if (current is not { } pair)
            return;
        pendingConnection = true;
        if (Job.Trigger != Trigger.OnChange)
            return;

        try
        {
            watchers = [Watch(pair.Left.Path, data)];
            watchers = [.. watchers, Watch(pair.Right.Path, data)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Interlocked.Exchange(ref watcherError, 1);
            Dispose();
        }
    }

    private FileSystemWatcher Watch(string path, string data)
    {
        var watcher = new FileSystemWatcher(path)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
        };
        watcher.Changed += (_, e) => Mark(e.FullPath);
        watcher.Created += (_, e) => Mark(e.FullPath);
        watcher.Deleted += (_, e) => Mark(e.FullPath);
        watcher.Renamed += (_, e) => { Mark(e.OldFullPath); Mark(e.FullPath); };
        watcher.Error += (_, _) =>
        {
            Interlocked.Exchange(ref watcherError, 1);
            Interlocked.Exchange(ref changeDue, DateTime.UtcNow.AddSeconds(20).Ticks);
        };
        try { watcher.EnableRaisingEvents = true; }
        catch { watcher.Dispose(); throw; }
        return watcher;

        void Mark(string changed)
        {
            if (!Paths.Under(changed, data) && !Paths.IsTemporary(Path.GetFileName(changed)))
                Interlocked.Exchange(ref changeDue, DateTime.UtcNow.AddSeconds(20).Ticks);
        }
    }

    public void Dispose()
    {
        foreach (var watcher in watchers)
            watcher.Dispose();
        watchers = [];
    }
}
