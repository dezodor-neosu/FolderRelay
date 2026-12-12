using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FolderRelay;

internal sealed class Engine(Store store, string appDirectory)
{
    private static readonly StringComparer Names = Paths.Comparer;
    private const string Vertical = "Папка удалена с одной стороны, а её содержимое изменилось с другой";
    private const string Structure = "Тип или регистр имени отличается. Сначала устраните различие в папках";
    private const string Modified = "Обе стороны изменились после предыдущего запуска";

    public (Endpoint Left, Endpoint Right) Endpoints(Job job)
    {
        var left = Paths.Resolve(job.Left, appDirectory);
        var right = Paths.Resolve(job.Right, appDirectory);
        if (Paths.Under(left.Identity, right.Identity) || Paths.Under(right.Identity, left.Identity) ||
            Paths.Under(left.Path, right.Path) || Paths.Under(right.Path, left.Path))
            throw new IOException("Папки должны быть разными и не должны быть вложены друг в друга.");
        if (Paths.Under(left.Path, store.Path) || Paths.Under(right.Path, store.Path))
            throw new IOException("Папка задания не может находиться в служебном каталоге Folder Relay.");
        return (left, right);
    }

    public Plan Analyze(Job job, CancellationToken token, IProgress<RunProgress>? progress = null)
        => BuildPlan(job, token, progress, null);

    private Plan BuildPlan(Job job, CancellationToken token, IProgress<RunProgress>? progress, Plan? preview)
    {
        var (left, right) = Endpoints(job);
        if (preview is not null && (left != preview.Left || right != preview.Right))
            throw StalePlan();
        var previous = store.ReadState(job.Id, Pair(job, left, right));
        var unchanged = new Dictionary<string, (FileVersion Version, string Hash)>(StringComparer.Ordinal);
        var excluded = new HashSet<string>(Names);
        var include = new Patterns(job.Include);
        var exclude = new Patterns(job.Exclude);
        progress?.Report(new RunProgress("Читаю левую папку…"));
        var selected = new HashSet<string>(Names);
        var keepLeft = new HashSet<string>(Names);
        var keepRight = new HashSet<string>(Names);
        var l = Scan(left, job, include, exclude, excluded, selected, keepLeft, token, ScanHash);
        progress?.Report(new RunProgress("Читаю правую папку…"));
        var r = Scan(right, job, include, exclude, excluded, selected, keepRight, token, ScanHash);
        var keys = selected
            .Where(key => !excluded.Contains(key) && !Paths.Parents(key).Any(excluded.Contains))
            .OrderBy(key => key, Names).ToArray();
        foreach (var path in excluded)
        {
            keepLeft.UnionWith(Paths.Parents(path));
            keepRight.UnionWith(Paths.Parents(path));
        }
        foreach (var path in l.Keys.Where(path => !selected.Contains(path)))
            keepLeft.UnionWith(Paths.Parents(path));
        foreach (var path in r.Keys.Where(path => !selected.Contains(path)))
            keepRight.UnionWith(Paths.Parents(path));

        var blocked = new Dictionary<string, string>(Names);
        foreach (var key in keys)
        {
            token.ThrowIfCancellationRequested();
            l.TryGetValue(key, out var a);
            r.TryGetValue(key, out var b);
            previous.Entries.TryGetValue(key, out var old);
            if (a is not null && b is not null &&
                (a.IsDirectory != b.IsDirectory || !string.Equals(a.Relative, b.Relative, StringComparison.Ordinal)))
                blocked[key] = Structure;

            if (job.Mode != Mode.TwoWay || !job.Delete)
                continue;
            foreach (var parent in Paths.Parents(key))
            {
                if (!previous.Entries.TryGetValue(parent, out var oldParent) || !oldParent.IsDirectory)
                    continue;
                if ((!l.ContainsKey(parent) && r.ContainsKey(parent) && b is not null && !Entry.Same(b, old)) ||
                    (!r.ContainsKey(parent) && l.ContainsKey(parent) && a is not null && !Entry.Same(a, old)))
                    blocked.TryAdd(parent, Vertical);
            }
        }

        var rows = new List<Row>(keys.Length);
        foreach (var key in keys)
        {
            token.ThrowIfCancellationRequested();
            l.TryGetValue(key, out var a);
            r.TryGetValue(key, out var b);
            previous.Entries.TryGetValue(key, out var old);
            var reason = BlockingReason(key, blocked);
            var row = reason is null ? Decide(job, key, a, b, old) :
                new Row(key, a, b, Change.Conflict, reason);
            if (reason == Structure && !Paths.Parents(key).Any(blocked.ContainsKey))
                row = CaseRename(job, a, b, old) ?? row;
            if ((row.Action == Change.DeleteLeft && a!.IsDirectory && keepLeft.Contains(key)) ||
                (row.Action == Change.DeleteRight && b!.IsDirectory && keepRight.Contains(key)))
                row = row with { Action = Change.None, Reason = "Папка содержит исключённые объекты" };
            rows.Add(row);
            // Only matching pairs can skip hashing. This also excludes both halves of a move.
            if (preview is null && (row.Action != Change.None || a is null || b is null))
            {
                if (a?.Hash is not null)
                    unchanged.Remove(Path.Combine(left.Path, a.Relative));
                if (b?.Hash is not null)
                    unchanged.Remove(Path.Combine(right.Path, b.Relative));
            }
        }
        return new Plan(job, left, right, CombineMoves(rows, previous, job, token), previous, unchanged);

        string ScanHash(string path)
        {
            using var stream = File.OpenRead(path);
            if (preview is not null)
            {
                if (preview.Unchanged.TryGetValue(path, out var cached) &&
                    FileVersion.Read(stream.SafeFileHandle) == cached.Version)
                    return cached.Hash;
                return Digest(stream, null, token);
            }

            var version = FileVersion.Read(stream.SafeFileHandle);
            var hash = Digest(stream, null, token);
            if (version is { } known)
                unchanged.Add(path, (known, hash));
            return hash;
        }

        static string? BlockingReason(string key, Dictionary<string, string> blocked)
        {
            if (blocked.TryGetValue(key, out var reason))
                return reason;
            foreach (var parent in Paths.Parents(key))
                if (blocked.TryGetValue(parent, out reason))
                    return reason;
            return null;
        }
    }

    private static Row? CaseRename(Job job, Entry? left, Entry? right, Entry? previous)
    {
        if (left?.Hash is null || right?.Hash != left.Hash ||
            Path.GetDirectoryName(left.Relative) != Path.GetDirectoryName(right.Relative))
            return null;

        var row = new Row(left.Relative, left, right, Change.None, "");
        if (job.Mode == Mode.Backup || previous?.Relative == right.Relative)
            return AsMove(row, right, toRight: true);
        if (previous?.Relative == left.Relative)
            return AsMove(row, left, toRight: false);
        return null;
    }

    private static IReadOnlyList<Row> CombineMoves(List<Row> rows, Baseline previous, Job job, CancellationToken token)
    {
        var removed = new HashSet<string>(Names);
        var replacements = new Dictionary<string, Row>(Names);
        HashSet<string>? ambiguousHashes = null;
        Match(toRight: true);
        if (job.Mode == Mode.TwoWay)
            Match(toRight: false);
        if (removed.Count == 0)
            return rows;
        return rows.Where(row => !removed.Contains(row.Relative))
            .Select(row => replacements.GetValueOrDefault(row.Relative, row)).ToArray();

        void Match(bool toRight)
        {
            var copy = toRight ? Change.ToRight : Change.ToLeft;
            var delete = toRight ? Change.DeleteRight : Change.DeleteLeft;
            var additions = rows.Where(row => row.Action == copy &&
                    (toRight ? row.Right : row.Left) is null && (toRight ? row.Left : row.Right)?.Hash is not null &&
                    !previous.Entries.ContainsKey(row.Relative))
                .ToLookup(row => (toRight ? row.Left : row.Right)!.Hash!);
            var oldNames = rows.Where(row => CanMoveOldName(row, toRight, delete))
                .ToLookup(row => (toRight ? row.Right : row.Left)!.Hash!);
            foreach (var group in additions)
            {
                token.ThrowIfCancellationRequested();
                if (group.Count() != 1 || oldNames[group.Key].Count() != 1)
                    continue;
                if (!job.Delete && (ambiguousHashes ??= FindAmbiguousHashes()).Contains(group.Key))
                    continue;
                var added = group.Single();
                var oldName = oldNames[group.Key].Single();
                removed.Add(oldName.Relative);
                replacements.Add(added.Relative, AsMove(added, (toRight ? oldName.Right : oldName.Left)!, toRight));
            }
        }

        bool CanMoveOldName(Row row, bool toRight, Change delete)
        {
            var source = toRight ? row.Left : row.Right;
            var target = toRight ? row.Right : row.Left;
            if (source is not null || target?.Hash is null)
                return false;
            if (row.Action == delete)
                return true;
            return !job.Delete && row.Action == Change.None &&
                previous.Entries.TryGetValue(row.Relative, out var old) && old == target;
        }

        HashSet<string> FindAmbiguousHashes()
        {
            // Without permission to propagate deletions, evidence of a rename must be unique
            // in the previous synchronization and in each folder.
            return Duplicates(previous.Entries.Values.Select(entry => entry.Hash))
                .Concat(Duplicates(rows.Select(row => row.Left?.Hash)))
                .Concat(Duplicates(rows.Select(row => row.Right?.Hash)))
                .ToHashSet(StringComparer.Ordinal);

            static IEnumerable<string> Duplicates(IEnumerable<string?> hashes) =>
                hashes.OfType<string>().GroupBy(hash => hash).Where(group => group.Count() > 1)
                    .Select(group => group.Key);
        }
    }

    private static Row AsMove(Row row, Entry previousTarget, bool toRight) => row with
    {
        Relative = (toRight ? row.Left : row.Right)!.Relative,
        Action = toRight ? Change.MoveRight : Change.MoveLeft,
        Reason = toRight ? "Путь изменился слева" : "Путь изменился справа",
        PreviousTarget = previousTarget
    };

    private Dictionary<string, Entry> Scan(Endpoint endpoint, Job job, Patterns include, Patterns exclude,
        HashSet<string> excluded, HashSet<string> selected, HashSet<string> keep, CancellationToken token,
        Func<string, string> scanHash)
    {
        var entries = new Dictionary<string, Entry>(Names);
        var seen = new HashSet<string>(Names);
        var pending = new Stack<string>();
        pending.Push(endpoint.Path);
        while (pending.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            Paths.CheckDirectoryChain(directory);
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(endpoint.Path, path);
                if (!seen.Add(relative))
                    throw new IOException($"В «{endpoint.Path}» есть имена, различающиеся только регистром: {relative}.");
                var attributes = File.GetAttributes(path);
                if (Paths.Under(path, store.Path) || Names.Equals(path, Path.Combine(appDirectory, "FolderRelay.exe")) ||
                    Paths.IsTemporary(Path.GetFileName(path)) ||
                    (attributes & FileAttributes.ReparsePoint) != 0 ||
                    (!job.IncludeHidden && (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) ||
                    exclude.Matches(relative))
                {
                    excluded.Add(relative);
                    continue;
                }

                bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                if (isDirectory)
                    pending.Push(path);
                bool matches = include.Empty || include.Matches(relative) ||
                    Paths.Parents(relative).Any(include.Matches);
                if (isDirectory || matches)
                    entries.Add(relative, new Entry(relative, isDirectory ? null : scanHash(path)));
                else
                    keep.UnionWith(Paths.Parents(relative));
                if (matches)
                {
                    selected.Add(relative);
                    foreach (var parent in Paths.Parents(relative))
                        if (!selected.Add(parent))
                            break;
                }
            }
        }
        return entries;
    }

    private static Row Decide(Job job, string key, Entry? left, Entry? right, Entry? previous)
    {
        Row Result(Change change, string reason, bool canResolve = false) =>
            new(key, left, right, change, reason, canResolve);

        if (Entry.Same(left, right))
            return Result(Change.None, "");
        if (job.Mode == Mode.Backup)
            return left is not null ? Result(Change.ToRight, "Копия с левой стороны") :
                job.Delete ? Result(Change.DeleteRight, "На исходной стороне отсутствует") :
                Result(Change.None, "Файл или папка есть только в копии");

        if (previous is null)
        {
            if (left is null)
                return Result(Change.ToLeft, "Новый объект справа");
            if (right is null)
                return Result(Change.ToRight, "Новый объект слева");
            return Result(Change.Conflict, "При первом сравнении содержимое различается", true);
        }

        var leftChanged = !Entry.Same(left, previous);
        var rightChanged = !Entry.Same(right, previous);
        if (leftChanged && rightChanged)
            return Result(Change.Conflict, Modified, true);
        if (leftChanged)
            return left is not null ? Result(Change.ToRight, "Изменено слева") :
                job.Delete ? Result(Change.DeleteRight, "Удалено слева") : Result(Change.None, "Перенос удалений выключен");
        return right is not null ? Result(Change.ToLeft, "Изменено справа") :
            job.Delete ? Result(Change.DeleteLeft, "Удалено справа") : Result(Change.None, "Перенос удалений выключен");
    }

    private static IOException StalePlan() =>
        new("Содержимое папок изменилось после анализа. Выполните анализ ещё раз.");

    public RunResult Apply(Plan plan, IReadOnlyDictionary<string, Change> choices, bool automatic,
        CancellationToken token, IProgress<RunProgress>? progress = null, Change? conflictDefault = null)
    {
        using var lease = VolumeLease.Acquire(plan.Left, plan.Right);
        var checkedPlan = BuildPlan(plan.Job, token, progress, plan);
        if (!plan.Rows.SequenceEqual(checkedPlan.Rows) ||
            !plan.Previous.Entries.OrderBy(x => x.Key, Names)
                .SequenceEqual(checkedPlan.Previous.Entries.OrderBy(x => x.Key, Names)))
            throw StalePlan();

        var effective = ResolveChoices(plan, choices, conflictDefault);
        var actions = plan.Rows.Select(row => (Row: row, Action: Choice(row, effective))).ToArray();
        int conflicts = actions.Count(item => item.Action == Change.Conflict);
        if (automatic && (conflicts > 0 || actions.Any(item => IsDeletion(item.Action))))
            return new RunResult(0, actions.Count(item => item.Action != Change.None), "Для удаления или разрешения конфликтов откройте задание и проверьте план.");

        var next = new Dictionary<string, Entry>(Names);
        foreach (var item in actions)
        {
            var row = item.Row;
            if (row.Action == Change.None && Entry.Same(row.Left, row.Right) && row.Left is not null)
                next[row.Relative] = row.Left;
            else if (plan.Previous.Entries.TryGetValue(row.Relative, out var old))
                next[row.Relative] = old;
            if (row.PreviousTarget is { } prior && plan.Previous.Entries.TryGetValue(prior.Relative, out var previous))
                next[prior.Relative] = previous;
        }

        var run = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
        var work = actions.Where(item => item.Action is not (Change.None or Change.Conflict))
            .OrderBy(item => Order(item.Row, item.Action))
            .ThenBy(item => item.Action is Change.DeleteLeft or Change.DeleteRight
                ? -item.Row.Relative.Count(c => c == '\\') : item.Row.Relative.Count(c => c == '\\'))
            .ToArray();
        int applied = 0;
        string? error = null;
        bool stopped = false;
        foreach (var item in work)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                progress?.Report(new RunProgress($"{applied + 1} / {work.Length}   {item.Row.DisplayPath}", applied, work.Length));
                var synced = ApplyOne(plan, item.Row, item.Action, run, token);
                if (item.Row.PreviousTarget is { } prior)
                    next.Remove(prior.Relative);
                if (synced is null)
                    next.Remove(item.Row.Relative);
                else
                    next[item.Row.Relative] = synced;
                applied++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                stopped = ex is OperationCanceledException;
                error = stopped ? "Операция остановлена." : ex.Message;
                break;
            }
        }

        store.WriteState(plan.Job.Id, Pair(plan.Job, plan.Left, plan.Right), new Baseline(next));
        return new RunResult(applied, conflicts + work.Length - applied, error, stopped);
    }

    private Entry? ApplyOne(Plan plan, Row row, Change action, string run, CancellationToken token)
    {
        var targetIsRight = action is Change.ToRight or Change.DeleteRight or Change.MoveRight;
        var sourceRoot = targetIsRight ? plan.Left : plan.Right;
        var targetRoot = targetIsRight ? plan.Right : plan.Left;
        var source = targetIsRight ? row.Left : row.Right;
        var target = targetIsRight ? row.Right : row.Left;
        var sourcePath = Path.Combine(sourceRoot.Path, source?.Relative ?? row.Relative);
        var targetPath = Path.Combine(targetRoot.Path, target?.Relative ?? row.Relative);

        if (row.PreviousTarget is { } prior)
        {
            MoveFile(sourceRoot, targetRoot, row.Relative, prior, source!, token);
            return source;
        }

        Paths.CheckDirectoryChain(Path.GetDirectoryName(targetPath)!);
        if (source is not null)
            Paths.CheckDirectoryChain(Path.GetDirectoryName(sourcePath)!);
        Verify(sourcePath, source, token);
        Verify(targetPath, target, token);

        if (IsDeletion(action))
        {
            if (target!.IsDirectory)
            {
                if (Directory.EnumerateFileSystemEntries(targetPath).Any())
                    throw new IOException($"Папка «{row.Relative}» содержит файлы вне плана и сохранена.");
                Directory.Delete(targetPath);
            }
            else
            {
                Archive(plan, targetPath, target, run, targetIsRight, token);
                Verify(targetPath, target, token);
                Verify(sourcePath, null, token);
                File.Delete(targetPath);
            }
            return null;
        }

        if (source!.IsDirectory)
        {
            Directory.CreateDirectory(targetPath);
            return source;
        }

        var temporary = Path.Combine(Path.GetDirectoryName(targetPath)!, $".folder-relay-{Guid.NewGuid():N}.tmp");
        try
        {
            CopyVerified(sourcePath, temporary, source.Hash!, token);
            if (target is not null)
                Archive(plan, targetPath, target, run, targetIsRight, token);
            Verify(targetPath, target, token);
            token.ThrowIfCancellationRequested();
            Paths.CheckDirectoryChain(Path.GetDirectoryName(targetPath)!);
            File.Move(temporary, targetPath, overwrite: target is not null);
            return source;
        }
        finally { File.Delete(temporary); }
    }

    private static void MoveFile(Endpoint sourceRoot, Endpoint targetRoot, string relative, Entry prior,
        Entry source, CancellationToken token)
    {
        var oldPath = Path.Combine(targetRoot.Path, prior.Relative);
        var newPath = Path.Combine(targetRoot.Path, relative);
        var sourcePath = Path.Combine(sourceRoot.Path, source.Relative);
        Paths.CheckDirectoryChain(Path.GetDirectoryName(oldPath)!);
        Paths.CheckDirectoryChain(Path.GetDirectoryName(newPath)!);
        Paths.CheckDirectoryChain(Path.GetDirectoryName(sourcePath)!);
        var caseOnly = Names.Equals(prior.Relative, relative);
        if (caseOnly)
        {
            VerifyExactName(sourcePath);
            VerifyExactName(oldPath);
        }
        else
        {
            Verify(newPath, null, token);
            Verify(Path.Combine(sourceRoot.Path, prior.Relative), null, token);
        }
        Verify(sourcePath, source, token);
        Verify(oldPath, prior, token);
        token.ThrowIfCancellationRequested();
        File.Move(oldPath, newPath);
    }

    private static void VerifyExactName(string path)
    {
        var name = Path.GetFileName(path);
        if (!Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!, name)
                .Any(entry => Path.GetFileName(entry) == name))
            throw Changed(path);
    }

    private void Archive(Plan plan, string path, Entry entry, string run, bool right, CancellationToken token)
    {
        var archive = Path.Combine(store.History, plan.Job.Id.ToString("N"), run, right ? "Right" : "Left", entry.Relative);
        var directory = Path.GetDirectoryName(archive)!;
        Directory.CreateDirectory(directory);
        Paths.CheckDirectoryChain(directory);
        try { CopyVerified(path, archive, entry.Hash!, token); }
        catch
        {
            File.Delete(archive);
            throw;
        }
    }

    private static void CopyVerified(string source, string destination, string expected, CancellationToken token)
    {
        var stamp = File.GetLastWriteTimeUtc(source);
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
        {
            if (Digest(input, output, token) != expected)
                throw Changed(source);
            output.Flush(flushToDisk: true);
        }
        File.SetLastWriteTimeUtc(destination, stamp);
    }

    private static void Verify(string path, Entry? expected, CancellationToken token)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) when (expected is null) { return; }
        catch (DirectoryNotFoundException) when (expected is null) { return; }
        if (expected is null || (attributes & FileAttributes.ReparsePoint) != 0 ||
            expected.IsDirectory != ((attributes & FileAttributes.Directory) != 0) ||
            (!expected.IsDirectory && expected.Hash != HashFile(path, token)))
            throw Changed(path);
    }

    private static IOException Changed(string path) => new($"«{path}» изменился во время синхронизации.");

    private static string HashFile(string path, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        return Digest(stream, null, token);
    }

    private static string Digest(Stream input, Stream? output, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var length = input.Read(buffer, 0, buffer.Length);
                if (length == 0)
                    return Convert.ToHexString(hash.GetHashAndReset());
                hash.AppendData(buffer, 0, length);
                output?.Write(buffer, 0, length);
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    public static bool IsDeletion(Change action) => action is Change.DeleteLeft or Change.DeleteRight;

    public static IReadOnlyDictionary<string, Change> ResolveChoices(Plan plan,
        IReadOnlyDictionary<string, Change> choices, Change? conflictDefault = null)
    {
        if (choices.Count == 0 && conflictDefault is null)
            return choices;

        var result = new Dictionary<string, Change>(choices, Names);
        var skippedFolders = new HashSet<string>(Names);
        var keepLeft = new HashSet<string>(Names);
        var keepRight = new HashSet<string>(Names);
        foreach (var row in plan.Rows)
        {
            if (row.CanResolve && conflictDefault is { } fallback)
            {
                var action = fallback == Change.None ? Change.None : row.Prefer(fallback == Change.ToRight);
                result.TryAdd(row.Relative, action);
            }
            if (!choices.TryGetValue(row.Relative, out var change) || change != Change.None)
                continue;
            if ((row.Action == Change.ToLeft && row.Right!.IsDirectory) ||
                (row.Action == Change.ToRight && row.Left!.IsDirectory))
                skippedFolders.Add(row.Relative);
        }

        foreach (var row in plan.Rows)
        {
            if (Choice(row, result) != Change.None && Paths.Parents(row.Relative).Any(skippedFolders.Contains))
                result[row.Relative] = Change.None;
            if (!result.TryGetValue(row.Relative, out var change) || change != Change.None)
                continue;
            var oldPath = row.PreviousTarget?.Relative ?? row.Relative;
            if (row.Action is Change.DeleteLeft or Change.MoveLeft)
                keepLeft.UnionWith(Paths.Parents(oldPath));
            if (row.Action is Change.DeleteRight or Change.MoveRight)
                keepRight.UnionWith(Paths.Parents(oldPath));
        }
        foreach (var row in plan.Rows)
        {
            if ((row.Action == Change.DeleteLeft && keepLeft.Contains(row.Relative)) ||
                (row.Action == Change.DeleteRight && keepRight.Contains(row.Relative)))
                result[row.Relative] = Change.None;
        }
        return result;
    }

    public static Change Choice(Row row, IReadOnlyDictionary<string, Change> choices)
    {
        if (!choices.TryGetValue(row.Relative, out var choice))
            return row.Action;
        return choice == Change.None || (row.CanResolve && (choice == row.Prefer(true) || choice == row.Prefer(false)))
            ? choice : row.Action;
    }

    private static int Order(Row row, Change action)
    {
        if (IsDeletion(action))
            return 2;
        if (action is Change.MoveLeft or Change.MoveRight)
            return 1;
        return (action == Change.ToRight ? row.Left : row.Right)!.IsDirectory ? 0 : 1;
    }

    private static string Pair(Job job, Endpoint left, Endpoint right)
    {
        string[] fields = [left.Identity, right.Identity, job.Include, job.Exclude, job.IncludeHidden.ToString()];
        if (job.Mode == Mode.Backup)
            fields = [.. fields, nameof(Mode.Backup)];
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(fields))));
    }
}




