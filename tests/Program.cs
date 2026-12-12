using FolderRelay;

(string Name, Action<Fixture> Run)[] checks =
[
    ("initial merge, nested and empty folders, restart", f =>
    {
        f.Put(f.Left, "nested/a.txt", "a");
        f.Put(f.Right, "b.txt", "b");
        Directory.CreateDirectory(Path.Combine(f.Right, "empty"));
        f.Sync(4);
        f.Expect(f.Left, "b.txt", "b");
        f.Expect(f.Right, "nested/a.txt", "a");
        Require(Directory.Exists(Path.Combine(f.Left, "empty")), "empty folder missing");
        var restarted = new Engine(new Store(f.Data), f.Root);
        Require(restarted.Analyze(f.Job, default).Rows.All(r => r.Action == Change.None), "restart baseline");
    }),
    ("same size and timestamp changes, version history", f =>
    {
        f.Put(f.Left, "a.txt", "one");
        f.Sync(1);
        var stamp = File.GetLastWriteTimeUtc(Path.Combine(f.Left, "a.txt"));
        f.Put(f.Left, "a.txt", "two");
        File.SetLastWriteTimeUtc(Path.Combine(f.Left, "a.txt"), stamp);
        f.Sync(1);
        f.Expect(f.Right, "a.txt", "two");
        Require(f.History().Any(path => File.ReadAllText(path) == "one"), "overwritten version missing");
    }),
    ("rename is a single operation in either sync direction", f =>
    {
        f.Job = f.Job with { Delete = true };
        f.Put(f.Left, "old.txt", "a");
        f.Sync(1);
        File.Move(Path.Combine(f.Left, "old.txt"), Path.Combine(f.Left, "new.txt"));
        var rename = f.Analyze().Rows.Single();
        Require(rename is { Action: Change.MoveRight, IsRename: true, DisplayPath: "old.txt → new.txt" },
            "left rename was not grouped");
        f.Sync(0, new Dictionary<string, Change> { ["new.txt"] = Change.None });
        f.Expect(f.Right, "old.txt", "a");
        Require(f.Analyze().Rows.Single().Action == Change.MoveRight, "skipping lost the old baseline");
        f.Sync(1);
        Require(!File.Exists(Path.Combine(f.Right, "old.txt")), "old name remains");
        f.Expect(f.Right, "new.txt", "a");
        Require(f.Analyze().Rows.Single().Action == Change.None, "rename baseline did not converge");

        File.Move(Path.Combine(f.Right, "new.txt"), Path.Combine(f.Right, "other.txt"));
        Require(f.Analyze().Rows.Single().Action == Change.MoveLeft, "right rename was not grouped");
        f.Sync(1);
        f.Expect(f.Left, "other.txt", "a");
    }),
    ("default sync propagates a rename and still preserves a standalone deletion", f =>
    {
        f.Put(f.Left, "old.txt", "same contents");
        f.Put(f.Left, "standalone.txt", "other contents");
        f.Sync(2);
        File.Move(Path.Combine(f.Left, "old.txt"), Path.Combine(f.Left, "new.txt"));
        File.Delete(Path.Combine(f.Left, "standalone.txt"));
        var plan = f.Analyze();
        Require(plan.Rows.Single(row => row.Relative == "new.txt").Action == Change.MoveRight,
            "with default settings the plan copies the new path and keeps the old path");
        f.Sync(1);
        f.Expect(f.Right, "new.txt", "same contents");
        Require(!File.Exists(Path.Combine(f.Right, "old.txt")), "duplicate under the old name");
        f.Expect(f.Right, "standalone.txt", "other contents");
    }),
    ("non-mirror backup detects renames after the first backup", f =>
    {
        f.Job = f.Job with { Mode = Mode.Backup };
        f.Put(f.Left, "old.txt", "same contents");
        f.Put(f.Right, "unrelated.txt", "keep");
        f.Sync(1);
        File.Move(Path.Combine(f.Left, "old.txt"), Path.Combine(f.Left, "new.txt"));
        Require(f.Analyze().Rows.Single(row => row.Relative == "new.txt").Action == Change.MoveRight,
            "non-mirror backup did not detect the previously synchronized file");
        f.Sync(1);
        Require(!File.Exists(Path.Combine(f.Right, "old.txt")), "duplicate in backup");
        f.Expect(f.Right, "unrelated.txt", "keep");
    }),
    ("default sync keeps old names when contents changed or the match is ambiguous", f =>
    {
        f.Put(f.Left, "old.txt", "same contents");
        f.Put(f.Left, "twin.txt", "same contents");
        f.Put(f.Left, "old-edit.txt", "before edit");
        f.Sync(3);
        File.Move(Path.Combine(f.Left, "old.txt"), Path.Combine(f.Left, "new.txt"));
        File.Move(Path.Combine(f.Left, "old-edit.txt"), Path.Combine(f.Left, "new-edit.txt"));
        f.Put(f.Left, "new-edit.txt", "after edit");
        Require(f.Analyze().Rows.Count(row => row.Action == Change.ToRight) == 2,
            "an ambiguous or edited file was treated as a rename");
        f.Sync(2);
        f.Expect(f.Right, "old.txt", "same contents");
        f.Expect(f.Right, "twin.txt", "same contents");
        f.Expect(f.Right, "old-edit.txt", "before edit");
    }),
    ("case-only filename change preserves the exact spelling", f =>
    {
        f.Put(f.Left, "file.txt", "a");
        f.Sync(1);
        // Use an intermediate name so the fixture works even on file systems that reject a direct case-only move.
        File.Move(Path.Combine(f.Left, "file.txt"), Path.Combine(f.Left, "intermediate.txt"));
        File.Move(Path.Combine(f.Left, "intermediate.txt"), Path.Combine(f.Left, "File.txt"));
        Require(f.Analyze().Rows.Single() is { Action: Change.MoveRight, DisplayPath: "file.txt → File.txt" },
            "case-only rename missing");
        f.Sync(1);
        Require(Path.GetFileName(Directory.GetFiles(f.Right).Single()) == "File.txt", "case was not changed");
        Require(f.Analyze().Rows.Single().Action == Change.None, "case-only rename did not converge");
    }),
    ("file move follows folder creation and precedes folder removal", f =>
    {
        f.Job = f.Job with { Delete = true };
        f.Put(f.Left, "before/a.txt", "a");
        f.Sync(2);
        Directory.Move(Path.Combine(f.Left, "before"), Path.Combine(f.Left, "after"));
        var plan = f.Analyze();
        Require(plan.Rows.Single(row => row.PreviousTarget is not null) is
            { Action: Change.MoveRight, IsRename: false, DisplayPath: @"before\a.txt → after\a.txt" }, "move missing");
        f.Sync(0, new Dictionary<string, Change> { ["after"] = Change.None });
        f.Expect(f.Right, "before/a.txt", "a");
        f.Sync(3);
        f.Expect(f.Right, "after/a.txt", "a");
        Require(!Directory.Exists(Path.Combine(f.Right, "before")), "empty folder was not removed");
    }),
    ("mirror groups a unique filename change and non-mirror keeps an untracked file", f =>
    {
        f.Job = f.Job with { Mode = Mode.Backup, Delete = true };
        f.Put(f.Left, "new.txt", "a");
        f.Put(f.Right, "old.txt", "a");
        Require(f.Analyze().Rows.Single().Action == Change.MoveRight, "mirror did not recognize the rename");
        f.Sync(1);
        f.Job = f.Job with { Delete = false };
        File.Delete(Path.Combine(f.Left, "new.txt"));
        f.Put(f.Right, "untracked.txt", "different file");
        f.Put(f.Left, "other.txt", "different file");
        f.Sync(1);
        f.Expect(f.Right, "new.txt", "a");
        f.Expect(f.Right, "other.txt", "different file");
        f.Expect(f.Right, "untracked.txt", "different file");
    }),
    ("identical candidates do not invent a rename", f =>
    {
        f.Job = f.Job with { Delete = true };
        f.Put(f.Left, "first.txt", "a");
        f.Put(f.Left, "second.txt", "a");
        f.Sync(2);
        File.Move(Path.Combine(f.Left, "first.txt"), Path.Combine(f.Left, "new.txt"));
        File.Delete(Path.Combine(f.Left, "second.txt"));
        var actions = f.Analyze().Rows.Select(row => row.Action).ToArray();
        Require(actions.Count(action => action == Change.DeleteRight) == 2 &&
            actions.Count(action => action == Change.ToRight) == 1, "ambiguous rename was guessed");
    }),
    ("rename rejects a destination that appeared after analysis", f =>
    {
        f.Job = f.Job with { Delete = true };
        f.Put(f.Left, "old.txt", "a");
        f.Sync(1);
        File.Move(Path.Combine(f.Left, "old.txt"), Path.Combine(f.Left, "new.txt"));
        var preview = f.Analyze();
        Require(preview.Rows.Single().Action == Change.MoveRight, "rename missing in initial plan");
        f.Put(f.Right, "new.txt", "independent");
        ExpectError(() => f.Apply(preview));
        f.Expect(f.Right, "old.txt", "a");
        f.Expect(f.Right, "new.txt", "independent");
    }),
    ("first and subsequent conflicts, manual resolution", f =>
    {
        f.Put(f.Left, "a.txt", "left");
        f.Put(f.Right, "a.txt", "right");
        var first = f.Analyze().Rows.Single();
        Require(first is { Action: Change.Conflict, CanResolve: true }, "first conflict missing");
        Require(f.Apply(f.Analyze(), automatic: true).Applied == 0, "automatic conflict applied");
        f.Sync(1, new Dictionary<string, Change> { ["a.txt"] = first.Prefer(true) });
        f.Expect(f.Right, "a.txt", "left");
        f.Put(f.Left, "a.txt", "second left");
        f.Put(f.Right, "a.txt", "second right");
        var later = f.Analyze().Rows.Single();
        Require(later is { Action: Change.Conflict, CanResolve: true }, "later conflict missing");
        f.Sync(1, new Dictionary<string, Change> { ["a.txt"] = later.Prefer(false) });
        f.Expect(f.Left, "a.txt", "second right");
    }),
    ("conflict default fills in missing file choices", f =>
    {
        string[] names = ["default.txt", "override.txt", "skip.txt"];
        foreach (var name in names)
            f.Put(f.Left, name, "original");
        f.Sync(3);
        foreach (var name in names)
        {
            f.Put(f.Left, name, "left");
            f.Put(f.Right, name, "right");
        }
        f.Put(f.Right, "new.txt", "only right");
        var plan = f.Analyze();
        var choices = new Dictionary<string, Change>(Paths.Comparer)
        {
            ["override.txt"] = Change.ToLeft,
            ["skip.txt"] = Change.None
        };
        var result = f.Engine.Apply(plan, choices, false, default, conflictDefault: Change.ToRight);
        Require(result is { Applied: 3, Pending: 0, Error: null }, $"unexpected result: {result}");
        f.Expect(f.Right, "default.txt", "left");
        f.Expect(f.Left, "override.txt", "right");
        f.Expect(f.Left, "skip.txt", "left");
        f.Expect(f.Right, "skip.txt", "right");
        f.Expect(f.Left, "new.txt", "only right");

        var pending = f.Analyze();
        var skipped = f.Engine.Apply(pending, new Dictionary<string, Change>(), false, default,
            conflictDefault: Change.None);
        Require(skipped is { Applied: 0, Pending: 0, Error: null }, "skip default did not skip");
        f.Expect(f.Right, "skip.txt", "right");
    }),
    ("deletions on both sides, history, automatic pause", f =>
    {
        f.Job = f.Job with { Delete = true };
        f.Put(f.Left, "nested/a.txt", "a");
        f.Put(f.Right, "b.txt", "b");
        f.Sync(3);
        Directory.Delete(Path.Combine(f.Left, "nested"), true);
        File.Delete(Path.Combine(f.Right, "b.txt"));
        var plan = f.Analyze();
        Require(f.Apply(plan, automatic: true).Applied == 0, "automatic deletion");
        f.Sync(3);
        Require(!Directory.Exists(Path.Combine(f.Right, "nested")), "nested directory not deleted");
        Require(!File.Exists(Path.Combine(f.Left, "b.txt")), "left file not deleted");
        Require(f.History().Select(File.ReadAllText).ToHashSet().SetEquals(["a", "b"]), "deleted versions missing");
    }),
    ("edited descendant protects a deleted directory", f =>
    {
        f.Job = f.Job with { Delete = true };
        f.Put(f.Left, "dir/a.txt", "a");
        f.Put(f.Left, "dir/b.txt", "b");
        f.Sync(3);
        Directory.Delete(Path.Combine(f.Left, "dir"), true);
        f.Put(f.Right, "dir/a.txt", "change");
        Require(f.Analyze().Rows.All(r => r.Action == Change.Conflict), "subtree wasn't blocked");
        f.Sync(0);
        f.Expect(f.Right, "dir/b.txt", "b");
    }),
    ("stale preview rejects the whole batch", f =>
    {
        f.Put(f.Left, "a.txt", "a");
        f.Put(f.Left, "b.txt", "b");
        var preview = f.Analyze();
        f.Put(f.Right, "b.txt", "independent");
        ExpectError(() => f.Apply(preview));
        Require(!File.Exists(Path.Combine(f.Right, "a.txt")), "stale plan was partially applied");
    }),
    ("incremental validation detects edits with restored timestamps before any writes", f =>
    {
        f.Put(f.Left, "stable.txt", "one");
        f.Put(f.Left, "old.txt", "move");
        f.Sync(2);
        File.Move(Path.Combine(f.Left, "old.txt"), Path.Combine(f.Left, "new.txt"));
        f.Put(f.Left, "a.txt", "added");
        var preview = f.Analyze();
        var stable = Path.Combine(f.Right, "stable.txt");
        Require(preview.Unchanged.Keys.All(path => Path.GetFileName(path) == "stable.txt"),
            "planned files must be hashed again");
        using (var stream = File.OpenRead(stable))
            if (FileVersion.Read(stream.SafeFileHandle) is not null)
                Require(preview.Unchanged.ContainsKey(stable), "unchanged hash not cached");

        var stamp = File.GetLastWriteTimeUtc(stable);
        f.Put(f.Right, "stable.txt", "two");
        File.SetLastWriteTimeUtc(stable, stamp);
        ExpectError(() => f.Apply(preview));
        Require(!File.Exists(Path.Combine(f.Right, "a.txt")), "stale batch started");
        f.Expect(f.Right, "old.txt", "move");
    }),
    ("missing version data falls back to reading contents", f =>
    {
        f.Put(f.Left, "stable.txt", "one");
        f.Sync(1);
        f.Put(f.Left, "a.txt", "added");
        var preview = f.Analyze() with { Unchanged = new Dictionary<string, (FileVersion, string)>() };
        f.Put(f.Left, "stable.txt", "two");
        ExpectError(() => f.Apply(preview));
        Require(!File.Exists(Path.Combine(f.Right, "a.txt")), "unverified batch started");
    }),
    ("backup and mirror preserve original", f =>
    {
        f.Job = f.Job with { Mode = Mode.Backup };
        f.Put(f.Left, "a.txt", "source");
        f.Put(f.Right, "a.txt", "old");
        f.Put(f.Right, "b.txt", "extra");
        f.Sync(1);
        f.Expect(f.Right, "a.txt", "source");
        f.Expect(f.Right, "b.txt", "extra");
        f.Job = f.Job with { Delete = true };
        f.Sync(1);
        Require(!File.Exists(Path.Combine(f.Right, "b.txt")), "mirror didn't remove extra file");
        f.Expect(f.Left, "a.txt", "source");
    }),
    ("include patterns preserve unmatched files and existing parent", f =>
    {
        f.Job = f.Job with { Include = "sub/**/*.txt", Exclude = "*.tmp" };
        f.Put(f.Left, "sub/no.bin", "unmatched");
        f.Put(f.Right, "sub/new.txt", "new");
        f.Put(f.Right, "sub/deep/second.txt", "second");
        f.Put(f.Right, "sub/skip.tmp", "ignored");
        f.Sync(3);
        f.Expect(f.Left, "sub/new.txt", "new");
        f.Expect(f.Left, "sub/deep/second.txt", "second");
        Require(!File.Exists(Path.Combine(f.Left, "sub/skip.tmp")), "ignored file synced");
    }),
    ("mirror keeps a directory containing excluded objects", f =>
    {
        f.Job = f.Job with { Mode = Mode.Backup, Delete = true, Exclude = "*.keep" };
        f.Put(f.Right, "archive/stale.txt", "old");
        f.Put(f.Right, "archive/user.keep", "keep");
        f.Sync(1);
        f.Expect(f.Right, "archive/user.keep", "keep");
        Require(!File.Exists(Path.Combine(f.Right, "archive/stale.txt")), "stale file not removed");
    }),
    ("skipping a new directory or a deleted child preserves related paths", f =>
    {
        f.Job = f.Job with { Delete = true };
        f.Put(f.Left, "nested/a.txt", "a");
        f.Put(f.Left, "nested/b.txt", "b");
        f.Sync(0, new Dictionary<string, Change> { ["nested"] = Change.None });
        Require(!Directory.Exists(Path.Combine(f.Right, "nested")), "skipped directory was created");
        f.Sync(3);
        Directory.Delete(Path.Combine(f.Left, "nested"), true);
        f.Sync(1, new Dictionary<string, Change> { [@"nested\a.txt"] = Change.None });
        f.Expect(f.Right, "nested/a.txt", "a");
        Require(!File.Exists(Path.Combine(f.Right, "nested/b.txt")), "unskipped file was preserved");
    }),
    ("hidden on either side protects both files", f =>
    {
        f.Job = f.Job with { Mode = Mode.Backup, Delete = true };
        f.Put(f.Left, "hidden.txt", "hidden");
        f.Put(f.Right, "hidden.txt", "visible");
        File.SetAttributes(Path.Combine(f.Left, "hidden.txt"), FileAttributes.Hidden);
        f.Sync(0);
        f.Expect(f.Right, "hidden.txt", "visible");
        f.Job = f.Job with { IncludeHidden = true };
        f.Sync(1);
        f.Expect(f.Right, "hidden.txt", "hidden");
    }),
    ("blocked structural conflict cannot overwrite a folder", f =>
    {
        f.Job = f.Job with { Mode = Mode.Backup, Delete = true };
        f.Put(f.Left, "name", "file");
        f.Put(f.Right, "name/child.txt", "child");
        var plan = f.Analyze();
        Require(plan.Rows.All(r => r is { Action: Change.Conflict, CanResolve: false }), "structure not blocked");
        var result = f.Engine.Apply(plan, new Dictionary<string, Change>(), false, default,
            conflictDefault: Change.ToRight);
        Require(result.Applied == 0 && result.Pending == plan.Rows.Count, "default overrode a structural conflict");
        f.Expect(f.Right, "name/child.txt", "child");
    }),
    ("absent source and overlapping paths rejected", f =>
    {
        ExpectError(() => f.Engine.Analyze(f.Job with { Left = f.Root }, default));
        ExpectError(() => f.Engine.Analyze(f.Job with { Left = Path.Combine(f.Root, "absent") }, default));
        ExpectError(() => f.Engine.Analyze(f.Job with { Left = @"\\example.invalid\share" }, default));
    }),
    ("portable relative and volume-label paths", f =>
    {
        var byRelative = Paths.Resolve(@".\left", f.Root);
        Require(byRelative == Paths.Resolve(f.Left, f.Root), "relative mapping mismatch");
        var drive = new DriveInfo(Path.GetPathRoot(f.Root)!);
        var relative = Path.GetRelativePath(drive.RootDirectory.FullName, f.Left);
        Require(Paths.ResolveLabel("USB", relative, [drive.RootDirectory.FullName]) == byRelative.Path, "label path mismatch");
        ExpectError(() => Paths.ResolveLabel("USB", relative, []));
        ExpectError(() => Paths.ResolveLabel("USB", relative, [@"D:\", @"E:\"]));
        if (!string.IsNullOrWhiteSpace(drive.VolumeLabel))
        {
            var volumeRelative = Path.GetRelativePath(drive.RootDirectory.FullName, f.Left);
            Require(Paths.Resolve($"={drive.VolumeLabel}:\\{volumeRelative}", f.Root) == byRelative, "label mapping mismatch");
        }
        ExpectError(() => Paths.Resolve(@".\..", f.Root));
    }),
    ("preserve partial changes if destination becomes unwritable", f =>
    {
        f.Put(f.Left, "a.txt", "old a");
        f.Put(f.Left, "b.txt", "old b");
        f.Sync(2);
        f.Put(f.Left, "a.txt", "new a");
        f.Put(f.Left, "b.txt", "new b");
        var file = Path.Combine(f.Right, "b.txt");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try
        {
            var result = f.Apply(f.Analyze());
            Require(result is { Applied: 1, Pending: 1, Error: not null }, "incorrect partial result");
            f.Expect(f.Right, "a.txt", "new a");
            f.Expect(f.Right, "b.txt", "old b");
        }
        finally { File.SetAttributes(file, FileAttributes.Normal); }
        f.Sync(1);
        f.Expect(f.Right, "b.txt", "new b");
    })
];

foreach (var (name, check) in checks)
{
    using var fixture = new Fixture();
    check(fixture);
    Console.WriteLine($"PASS {name}");
}
Console.WriteLine($"{checks.Length} checks passed.");

static void Require(bool condition, string message)
{
    if (!condition)
        throw new Exception(message);
}
static void ExpectError(Action action)
{
    try { action(); }
    catch (IOException) { return; }
    throw new Exception("Expected an I/O failure.");
}

internal sealed class Fixture : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("folder-relay-check-").FullName;
    public string Left => Path.Combine(Root, "left");
    public string Right => Path.Combine(Root, "right");
    public string Data => Path.Combine(Root, "data");
    public Engine Engine { get; }
    public Job Job { get; set; }
    private readonly Store store;

    public Fixture()
    {
        Directory.CreateDirectory(Left);
        Directory.CreateDirectory(Right);
        store = new Store(Data);
        Engine = new Engine(store, Root);
        Job = new Job { Name = "check", Left = Left, Right = Right };
    }

    public void Put(string root, string relative, string body)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, body);
    }

    public void Expect(string root, string relative, string body)
    {
        if (File.ReadAllText(Path.Combine(root, relative)) != body)
            throw new Exception($"Unexpected contents for {relative}");
    }

    public Plan Analyze() => Engine.Analyze(Job, default);
    public RunResult Apply(Plan plan, IReadOnlyDictionary<string, Change>? choices = null, bool automatic = false) =>
        Engine.Apply(plan, choices ?? new Dictionary<string, Change>(), automatic, default);

    public void Sync(int expected, IReadOnlyDictionary<string, Change>? choices = null)
    {
        var result = Apply(Analyze(), choices);
        if (result.Applied != expected || result.Error is not null)
            throw new Exception($"Expected {expected} operations, got {result}");
    }

    public IEnumerable<string> History() => Directory.EnumerateFiles(store.History, "*", SearchOption.AllDirectories);
    public void Dispose() => Directory.Delete(Root, true);
}


