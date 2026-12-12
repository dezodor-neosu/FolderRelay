using System.Text.Json;

namespace FolderRelay;

internal enum Mode { TwoWay, Backup }
internal enum Change { None, ToRight, ToLeft, DeleteLeft, DeleteRight, MoveLeft, MoveRight, Conflict }
internal enum Trigger { Manual, Startup, Connection, Interval, OnChange }

internal sealed record Job
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string Left { get; init; } = "";
    public string Right { get; init; } = "";
    public Mode Mode { get; init; }
    public bool Delete { get; init; }
    public bool IncludeHidden { get; init; }
    public string Include { get; init; } = "";
    public string Exclude { get; init; } = "";
    public Trigger Trigger { get; init; }
    public int Interval { get; init; } = 60;
}

internal sealed record Entry(string Relative, string? Hash)
{
    public bool IsDirectory => Hash is null;
    public static bool Same(Entry? a, Entry? b) =>
        a?.Hash == b?.Hash && (a is null) == (b is null);
}

internal sealed record Row(string Relative, Entry? Left, Entry? Right, Change Action, string Reason,
    bool CanResolve = false, Entry? PreviousTarget = null)
{
    public string DisplayPath => PreviousTarget is null ? Relative : $"{PreviousTarget.Relative} → {Relative}";
    public bool IsRename => PreviousTarget is not null &&
        Paths.Comparer.Equals(Path.GetDirectoryName(PreviousTarget.Relative), Path.GetDirectoryName(Relative));

    public Change Prefer(bool left) => left
        ? Left is null ? Change.DeleteRight : Change.ToRight
        : Right is null ? Change.DeleteLeft : Change.ToLeft;
}

internal sealed record Endpoint(string Path, string Identity);
internal sealed record Baseline(Dictionary<string, Entry> Entries);
internal sealed record Plan(Job Job, Endpoint Left, Endpoint Right, IReadOnlyList<Row> Rows,
    Baseline Previous, IReadOnlyDictionary<string, (FileVersion Version, string Hash)> Unchanged);
internal readonly record struct RunProgress(string Message, int Completed = 0, int Total = 0);
internal sealed record RunResult(int Applied, int Pending, string? Error, bool Stopped = false);

internal sealed class Store(string path)
{
    public string Path { get; } = System.IO.Path.GetFullPath(path);
    private string JobsPath => System.IO.Path.Combine(Path, "jobs.json");
    public string History => System.IO.Path.Combine(Path, "history");
    public string LogPath => System.IO.Path.Combine(Path, "activity.log");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public List<Job> ReadJobs() => Read<List<Job>>(JobsPath) ?? [];
    public void WriteJobs(List<Job> jobs) => Write(JobsPath, jobs);
    public List<Job> ReadExport(string file) => Read<List<Job>>(file)
        ?? throw new IOException("Файл заданий отсутствует.");
    public void Export(string file, IEnumerable<Job> jobs) => Write(file, jobs);

    public Baseline ReadState(Guid id, string pair)
    {
        var state = Read<Baseline>(StatePath(id, pair));
        return new Baseline(new Dictionary<string, Entry>(state?.Entries ?? [], StringComparer.OrdinalIgnoreCase));
    }

    public void WriteState(Guid id, string pair, Baseline baseline) => Write(StatePath(id, pair), baseline);

    public void Log(string message) => File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
    private string StatePath(Guid id, string pair) => System.IO.Path.Combine(Path, "state", id.ToString("N"), pair + ".json");

    private static T? Read<T>(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return JsonSerializer.Deserialize<T>(stream, Json) ?? throw new IOException($"Пустой JSON: {file}");
        }
        catch (FileNotFoundException) { return default; }
        catch (DirectoryNotFoundException) { return default; }
    }

    private static void Write<T>(string file, T value)
    {
        var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file))!;
        Directory.CreateDirectory(directory);
        var temporary = System.IO.Path.Combine(directory, $".folder-relay-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, file, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}


