using System.Diagnostics;

namespace FolderRelay;

internal sealed class MainForm : Form
{
    private static readonly Color Ink = Color.FromArgb(21, 33, 54);
    private static readonly Color Muted = Color.FromArgb(81, 99, 123);
    private static readonly Color Canvas = Color.FromArgb(239, 244, 250);
    private static readonly Color Line = Color.FromArgb(218, 228, 239);
    private static readonly Color Blue = Color.FromArgb(26, 78, 176);
    private static readonly Color Navy = Color.FromArgb(19, 38, 68);
    private static readonly Color ConflictBackground = Color.FromArgb(252, 221, 221);
    private static readonly Color SelectedConflictBackground = Color.FromArgb(246, 202, 202);
    private const int OperationColumn = 1;

    private readonly Store store;
    private readonly Engine engine;
    private readonly List<Job> jobs;
    private readonly ListBox jobList = new();
    private readonly Label heading = new();
    private readonly Label subtitle = new();
    private readonly Label leftPath = new();
    private readonly Label rightPath = new();
    private readonly Label summary = new();
    private readonly ProgressLabel status = new();
    private readonly DataGridView grid = new();
    private readonly ComboBox view = new();
    private readonly Button add = ButtonFor("+ Задание", true);
    private readonly Button edit = ButtonFor("Настройки");
    private readonly Button analyze = ButtonFor("Анализ", true);
    private readonly Button apply = ButtonFor("Синхронизировать", true);
    private readonly Button stop = ButtonFor("Стоп", true);
    private readonly Button rowMenu = ButtonFor("Действие");
    private readonly Button more = ButtonFor("Меню");
    private readonly Dictionary<string, Change> choices = new(Paths.Comparer);
    private readonly Dictionary<Guid, Automation> automations = [];
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 4000 };
    private Plan? plan;
    private Change? conflictDefault;
    private IReadOnlyDictionary<string, Change> effectiveChoices = new Dictionary<string, Change>();
    private CancellationTokenSource? active;
    private Job? Selected => jobList.SelectedItem as Job;
    private Job? displayedJob;
    private Row[] displayed = [];
    private bool hasResolvableConflicts;
    private bool switching;
    private bool closeWhenFinished;

    public MainForm(Store store, Engine engine)
    {
        this.store = store;
        this.engine = engine;
        jobs = store.ReadJobs();
        Text = "Folder Relay";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(920, 600);
        Size = new Size(1150, 755);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10);
        ForeColor = Ink;
        BackColor = Canvas;
        Build();
        ReloadJobs(jobs.FirstOrDefault()?.Id);
        RebuildAutomation(firstRun: true);
        timer.Tick += (_, _) => AutomationTick();
        Shown += (_, _) => timer.Start();
        FormClosing += (_, e) =>
        {
            if (active is null)
                return;
            e.Cancel = true;
            closeWhenFinished = true;
            active.Cancel();
        };
        FormClosed += (_, _) =>
        {
            timer.Dispose();
            foreach (var state in automations.Values)
                state.Dispose();
        };
    }

    private void Build()
    {
        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        Controls.Add(shell);

        var header = new Panel { Dock = DockStyle.Fill, BackColor = Navy, Margin = Padding.Empty };
        shell.Controls.Add(header, 0, 0);
        var brand = TextLabel("Folder Relay", 23, FontStyle.Bold, Color.White);
        brand.Location = new Point(24, 12);
        header.Controls.Add(brand);
        var tag = TextLabel("Синхронизация папок", 11, FontStyle.Regular, Color.FromArgb(193, 214, 240));
        tag.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        tag.Location = new Point(header.Width - 200, 26);
        header.Controls.Add(tag);
        header.Resize += (_, _) => tag.Left = header.Width - tag.Width - 26;

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 238));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.Controls.Add(body, 0, 1);
        var sidebar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Margin = Padding.Empty,
            Padding = new Padding(16, 20, 16, 14), BackColor = Color.White
        };
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        sidebar.Controls.Add(add, 0, 0);
        jobList.Dock = DockStyle.Fill;
        jobList.BorderStyle = BorderStyle.None;
        jobList.IntegralHeight = false;
        jobList.DisplayMember = nameof(Job.Name);
        jobList.DrawMode = DrawMode.OwnerDrawFixed;
        jobList.ItemHeight = 38;
        jobList.DrawItem += DrawJob;
        sidebar.Controls.Add(jobList, 0, 1);
        sidebar.Controls.Add(more, 0, 2);
        body.Controls.Add(sidebar, 0, 0);

        var workspace = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Margin = Padding.Empty,
            Padding = new Padding(20, 12, 20, 10)
        };
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 73));
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 51));
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.Controls.Add(workspace, 1, 0);

        var title = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        title.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        title.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        title.RowStyles.Add(new RowStyle(SizeType.Percent, 64));
        title.RowStyles.Add(new RowStyle(SizeType.Percent, 36));
        heading.Font = new Font("Segoe UI", 19, FontStyle.Bold);
        heading.AutoEllipsis = true;
        heading.Dock = DockStyle.Fill;
        heading.TextAlign = ContentAlignment.BottomLeft;
        subtitle.Dock = DockStyle.Fill;
        subtitle.ForeColor = Muted;
        subtitle.AutoEllipsis = true;
        title.Controls.Add(heading, 0, 0);
        title.Controls.Add(subtitle, 0, 1);
        title.Controls.Add(edit, 1, 0);
        title.SetRowSpan(edit, 2);
        edit.Anchor = AnchorStyles.Right;
        workspace.Controls.Add(title, 0, 0);

        var locations = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        locations.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        locations.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        locations.Controls.Add(PathCard("Левая папка", leftPath), 0, 0);
        locations.Controls.Add(PathCard("Правая папка", rightPath), 1, 0);
        workspace.Controls.Add(locations, 0, 1);

        var commands = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        foreach (var button in new[] { analyze, apply, stop })
            button.EnabledChanged += (_, _) => StyleButton(button, button.Enabled);
        commands.Controls.AddRange([analyze, apply, stop]);
        workspace.Controls.Add(commands, 0, 2);

        var filter = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = Padding.Empty };
        filter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filter.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155));
        filter.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        summary.Dock = DockStyle.Fill;
        summary.TextAlign = ContentAlignment.MiddleLeft;
        summary.ForeColor = Muted;
        summary.AutoEllipsis = true;
        view.DropDownStyle = ComboBoxStyle.DropDownList;
        view.Items.AddRange(["Изменения", "Конфликты", "Все объекты"]);
        view.SelectedIndex = 0;
        view.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        view.AccessibleName = "Фильтр результатов";
        rowMenu.Anchor = AnchorStyles.Right;
        filter.Controls.Add(summary, 0, 0);
        filter.Controls.Add(view, 1, 0);
        filter.Controls.Add(rowMenu, 2, 0);
        workspace.Controls.Add(filter, 0, 3);

        ConfigureGrid();
        workspace.Controls.Add(grid, 0, 4);
        status.Dock = DockStyle.Fill;
        status.Padding = new Padding(20, 0, 10, 0);
        status.ForeColor = Muted;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.AutoEllipsis = true;
        status.Margin = Padding.Empty;
        shell.Controls.Add(status, 0, 2);

        add.Click += (_, _) => Configure(null);
        edit.Click += (_, _) => Configure(Selected);
        jobList.SelectedIndexChanged += (_, _) =>
        {
            if (!switching && !ReferenceEquals(Selected, displayedJob))
                SelectJob();
        };
        jobList.DoubleClick += (_, _) => { if (Selected is { } job && active is null) Configure(job); };
        analyze.Click += async (_, _) => { if (Selected is { } job) await AnalyzeJob(job); };
        apply.Click += async (_, _) => await ApplyPlan();
        stop.Click += (_, _) => active?.Cancel();
        ConfigureMoreMenu();
        view.SelectedIndexChanged += (_, _) => RefreshRows();
        rowMenu.Click += (_, _) => ShowActionMenu();
    }

    private static Control PathCard(string name, Label value)
    {
        var card = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Padding = new Padding(11, 6, 8, 4),
            Margin = new Padding(0, 3, 5, 6), BackColor = Color.White
        };
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(TextLabel(name, 9, FontStyle.Bold, Muted), 0, 0);
        value.Dock = DockStyle.Fill;
        value.AutoEllipsis = true;
        card.Controls.Add(value, 0, 1);
        return card;
    }

    private void ConfigureGrid()
    {
        grid.Dock = DockStyle.Fill;
        grid.Margin = new Padding(0, 2, 0, 0);
        grid.VirtualMode = true;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.MultiSelect = true;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.BackgroundColor = Color.White;
        grid.BorderStyle = BorderStyle.FixedSingle;
        grid.GridColor = Line;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.ColumnHeadersHeight = 35;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Navy;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
        grid.DefaultCellStyle.ForeColor = Ink;
        grid.DefaultCellStyle.Padding = new Padding(5, 0, 2, 0);
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(215, 231, 254);
        grid.DefaultCellStyle.SelectionForeColor = Navy;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(247, 250, 254);
        grid.RowTemplate.Height = 30;
        AddColumn("Путь", 42);
        AddColumn("Операция", 25);
        AddColumn("Причина", 33);
        var linkFont = new Font(Font, FontStyle.Underline);
        grid.Disposed += (_, _) => linkFont.Dispose();
        grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex >= displayed.Length)
                return;
            var row = displayed[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => row.DisplayPath,
                OperationColumn => Describe(row, Engine.Choice(row, effectiveChoices), effectiveChoices.ContainsKey(row.Relative)),
                _ => row.Reason
            };
        };
        grid.CellFormatting += (_, e) =>
        {
            if (!IsConflictRow(e.RowIndex))
                return;
            e.CellStyle!.BackColor = ConflictBackground;
            e.CellStyle.SelectionBackColor = SelectedConflictBackground;
            if (e.ColumnIndex == OperationColumn && active is null)
            {
                e.CellStyle.Font = linkFont;
                e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = Blue;
            }
        };
        grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.RowIndex < displayed.Length)
                e.ToolTipText = $"{displayed[e.RowIndex].DisplayPath}\n{displayed[e.RowIndex].Reason}";
        };
        grid.CellMouseMove += (_, e) => grid.Cursor = IsConflictLink(e) ? Cursors.Hand : Cursors.Default;
        grid.CellMouseLeave += (_, _) => grid.Cursor = Cursors.Default;
        grid.CellMouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && IsConflictLink(e))
                ShowConflictMenu(e.RowIndex);
        };
        grid.KeyDown += (_, e) =>
        {
            if (active is null && e.Modifiers == Keys.None && e.KeyCode is Keys.Enter or Keys.Space &&
                grid.CurrentCellAddress is { X: OperationColumn, Y: var row } && IsConflictRow(row))
            {
                ShowConflictMenu(row);
                e.SuppressKeyPress = true;
            }
        };
        grid.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0)
                return;
            if (!grid.Rows[e.RowIndex].Selected)
                grid.CurrentCell = grid[e.ColumnIndex, e.RowIndex];
            ShowRowMenu(GetSelectedChanges(), grid.PointToClient(Cursor.Position));
        };
        grid.SelectionChanged += (_, _) => UpdateButtons();

        void AddColumn(string label, float weight) => grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = label, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable
        });
    }

    private bool IsConflictRow(int index) =>
        index >= 0 && index < displayed.Length && displayed[index].Action == Change.Conflict;

    private bool IsConflictLink(DataGridViewCellMouseEventArgs e) =>
        active is null && e.ColumnIndex == OperationColumn && IsConflictRow(e.RowIndex) &&
        grid[e.ColumnIndex, e.RowIndex].ContentBounds.Contains(e.X, e.Y);

    private void ShowConflictMenu(int index)
    {
        var bounds = grid.GetCellDisplayRectangle(OperationColumn, index, true);
        ShowRowMenu([displayed[index]], new Point(bounds.Left, bounds.Bottom));
    }

    private void DrawJob(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0)
            return;
        var job = (Job)jobList.Items[e.Index];
        var selected = (e.State & DrawItemState.Selected) != 0;
        using var brush = new SolidBrush(selected ? Color.FromArgb(226, 238, 255) : Color.White);
        e.Graphics.FillRectangle(brush, e.Bounds);
        var bounds = Rectangle.Inflate(e.Bounds, -10, 0);
        TextRenderer.DrawText(e.Graphics, job.Name, Font, bounds, selected ? Blue : Ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        e.DrawFocusRectangle();
    }

    private void ReloadJobs(Guid? selection)
    {
        switching = true;
        jobList.Items.Clear();
        foreach (var job in jobs)
            jobList.Items.Add(job);
        jobList.SelectedIndex = jobs.FindIndex(job => job.Id == selection);
        switching = false;
        SelectJob();
    }

    private void SelectJob()
    {
        var job = Selected;
        displayedJob = job;
        heading.Text = job?.Name ?? "Задания";
        subtitle.Text = job is null ? "Создайте задание и выберите две папки." :
            $"{(job.Mode == Mode.Backup ? "Резервная копия слева направо" : "Двусторонняя синхронизация")}  ·  {JobDialog.TriggerName(job.Trigger)}";
        leftPath.Text = job?.Left ?? "—";
        rightPath.Text = job?.Right ?? "—";
        if (active is null)
        {
            status.Text = "Готово";
            status.SetState(ProgressState.Idle);
        }
        ClearPlan();
    }

    private void Configure(Job? existing)
    {
        using var dialog = new JobDialog(existing);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        var job = dialog.Value!;
        var next = jobs.ToList();
        if (existing is null)
            next.Add(job);
        else
            next[next.FindIndex(x => x.Id == existing.Id)] = job;
        SaveJobs(next, job.Id);
    }

    private void SaveJobs(List<Job> next, Guid? selection)
    {
        try
        {
            store.WriteJobs(next);
            jobs.Clear();
            jobs.AddRange(next);
            ReloadJobs(selection);
            RebuildAutomation(firstRun: false);
        }
        catch (Exception ex) { Fail(ex); }
    }

    private async Task AnalyzeJob(Job job)
    {
        ClearPlan();
        await Run(job, async (token, progress) =>
        {
            plan = await Task.Run(() => engine.Analyze(job, token, progress), token);
            RefreshRows();
            status.Text = $"Анализ завершён · {job.Name}";
            Record($"{job.Name}: анализ, объектов {plan.Rows.Count}.");
            status.SetState(ProgressState.Succeeded);
        });
    }

    private async Task ApplyPlan()
    {
        if (plan is not { } current)
            return;
        var deletions = current.Rows.Count(row => Engine.IsDeletion(Engine.Choice(row, effectiveChoices)));
        if (deletions > 0 && MessageBox.Show(this,
                $"В плане {deletions} операций удаления. Прежние версии файлов сохранятся в истории. Продолжить?",
                "Подтвердите удаление", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
            != DialogResult.Yes)
            return;
        var selectedChoices = new Dictionary<string, Change>(choices, Paths.Comparer);
        var selectedDefault = conflictDefault;
        await Run(current.Job, async (token, progress) =>
        {
            try
            {
                var result = await Task.Run(() => engine.Apply(current, selectedChoices, false, token, progress,
                    selectedDefault), token);
                Report(current.Job, result, false);
            }
            finally { ClearPlan(); }
        });
    }

    private async Task Run(Job job, Func<CancellationToken, IProgress<RunProgress>, Task> work, bool automatic = false)
    {
        if (active is not null)
            return;
        using var cancellation = new CancellationTokenSource();
        active = cancellation;
        status.Text = $"{job.Name}  ·  Подготовка…";
        status.SetState(ProgressState.Running);
        UpdateButtons();
        grid.Invalidate();
        var progress = new Progress<RunProgress>(update =>
        {
            if (!ReferenceEquals(active, cancellation) || !status.IsRunning)
                return;
            status.Text = $"{job.Name}  ·  {update.Message}";
            status.SetState(ProgressState.Running, update.Completed, update.Total);
        });
        try { await work(cancellation.Token, progress); }
        catch (OperationCanceledException)
        {
            status.Text = $"Остановлено · {job.Name}";
            status.SetState(ProgressState.Idle);
        }
        catch (Exception ex)
        {
            status.SetState(ProgressState.Failed);
            Fail(ex, !automatic);
        }
        finally
        {
            active = null;
            UpdateButtons();
            grid.Invalidate();
            if (closeWhenFinished)
                Close();
        }
    }

    private void Report(Job job, RunResult result, bool automatic)
    {
        var text = $"{job.Name} · выполнено: {result.Applied} · осталось: {result.Pending}";
        if (result.Error is not null)
            text += $" · {result.Error}";
        status.Text = text;
        status.SetState(result.Stopped ? ProgressState.Idle :
            result.Error is null ? ProgressState.Succeeded : ProgressState.Failed);
        Record(text);
        if (!automatic && result.Error is not null)
            MessageBox.Show(this, text, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ClearPlan()
    {
        plan = null;
        choices.Clear();
        conflictDefault = null;
        RefreshRows();
    }

    private void RefreshRows()
    {
        var rows = plan?.Rows ?? [];
        hasResolvableConflicts = rows.Any(row => row.CanResolve);
        displayed = view.SelectedIndex switch
        {
            1 => rows.Where(row => row.Action == Change.Conflict).ToArray(),
            2 => rows.ToArray(),
            _ => rows.Where(row => row.Action != Change.None).ToArray()
        };
        if (grid.Columns.Count > 0)
            grid.RowCount = displayed.Length;
        RefreshChoices();
    }

    private void RefreshChoices()
    {
        var rows = plan?.Rows ?? [];
        effectiveChoices = plan is null ? choices : Engine.ResolveChoices(plan, choices, conflictDefault);
        grid.Invalidate();
        int changes = 0, conflicts = 0;
        foreach (var row in rows)
        {
            var action = Engine.Choice(row, effectiveChoices);
            if (action == Change.Conflict)
                conflicts++;
            else if (action != Change.None)
                changes++;
        }
        summary.Text = plan is not null ? $"Операции: {changes}   Конфликты: {conflicts}" :
            Selected is null ? "" : "Чтобы увидеть план, выполните анализ.";
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var idle = active is null;
        add.Enabled = more.Enabled = jobList.Enabled = idle;
        edit.Enabled = analyze.Enabled = idle && Selected is not null;
        apply.Enabled = idle && plan is not null;
        rowMenu.Enabled = idle && (hasResolvableConflicts || grid.SelectedRows.Count > 0);
        stop.Enabled = !idle;
    }

    private Row[] GetSelectedChanges() =>
        grid.SelectedRows.Cast<DataGridViewRow>().Where(row => row.Index >= 0 && row.Index < displayed.Length)
            .Select(row => displayed[row.Index]).Where(row => row.Action != Change.None).ToArray();

    private void ShowActionMenu()
    {
        var menu = new ContextMenuStrip();
        if (hasResolvableConflicts)
        {
            AddConflictActions(menu, global: true, conflictDefault, change =>
            {
                conflictDefault = change;
                RefreshChoices();
            });
        }

        var rows = GetSelectedChanges();
        if (rows.Length > 0)
        {
            if (menu.Items.Count > 0)
                menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Пропустить выбранное", null, (_, _) => SetChoices(rows, _ => Change.None));
            menu.Items.Add("Сбросить выбор для выделенных", null, (_, _) => SetChoices(rows, _ => null));
        }
        ShowMenu(menu, rowMenu, new Point(0, rowMenu.Height));
    }

    private void ShowRowMenu(Row[] rows, Point at)
    {
        if (active is not null || rows.Length == 0)
            return;

        var menu = new ContextMenuStrip();
        var conflicts = rows.Where(row => row.CanResolve).ToArray();
        if (rows.Length == 1 && conflicts.Length == 1)
        {
            var row = rows[0];
            Change? choice = null;
            if (choices.TryGetValue(row.Relative, out var selected))
                choice = selected == Change.None ? Change.None : selected == row.Prefer(true) ? Change.ToRight : Change.ToLeft;
            AddConflictActions(menu, global: false, choice, change =>
                SetChoices(rows, _ => change switch
                {
                    Change.ToRight => row.Prefer(true),
                    Change.ToLeft => row.Prefer(false),
                    _ => change
                }));
            ShowMenu(menu, grid, at);
            return;
        }

        if (conflicts.Length > 0)
        {
            menu.Items.Add("Принять левую версию", null, (_, _) =>
                SetChoices(conflicts, row => row.Prefer(true)));
            menu.Items.Add("Принять правую версию", null, (_, _) =>
                SetChoices(conflicts, row => row.Prefer(false)));
        }
        menu.Items.Add("Пропустить выбранное", null, (_, _) => SetChoices(rows, _ => Change.None));
        menu.Items.Add("Сбросить выбор для выделенных", null, (_, _) => SetChoices(rows, _ => null));
        ShowMenu(menu, grid, at);
    }

    private static void AddConflictActions(ContextMenuStrip menu, bool global, Change? current, Action<Change?> select)
    {
        var suffix = global ? " по умолчанию" : "";
        AddChoice("Принять левую версию" + suffix, Change.ToRight);
        AddChoice("Принять правую версию" + suffix, Change.ToLeft);
        AddChoice(global ? "Пропускать конфликты по умолчанию" : "Пропустить файл", Change.None);
        AddChoice(global ? "Без действия по умолчанию" : "Использовать действие по умолчанию", null);

        void AddChoice(string label, Change? choice)
        {
            var item = new ToolStripMenuItem(label) { Checked = current == choice };
            item.Click += (_, _) => select(choice);
            menu.Items.Add(item);
        }
    }

    private static void ShowMenu(ContextMenuStrip menu, Control anchor, Point at)
    {
        if (menu.Items.Count == 0)
        {
            menu.Dispose();
            return;
        }
        menu.Closed += (_, _) => anchor.BeginInvoke(menu.Dispose);
        menu.Show(anchor, at);
    }

    private void SetChoices(IEnumerable<Row> rows, Func<Row, Change?> select)
    {
        foreach (var row in rows)
            if (select(row) is { } change)
                choices[row.Relative] = change;
            else
                choices.Remove(row.Relative);
        RefreshChoices();
    }

    private void ConfigureMoreMenu()
    {
        var menu = new ContextMenuStrip();
        var duplicate = menu.Items.Add("Дублировать задание", null, (_, _) =>
        {
            if (Selected is not { } selected)
                return;
            var copy = selected with { Id = Guid.NewGuid(), Name = selected.Name + " (копия)", Trigger = Trigger.Manual };
            SaveJobs([.. jobs, copy], copy.Id);
        });
        var delete = menu.Items.Add("Удалить задание", null, (_, _) =>
        {
            if (Selected is { } selected && MessageBox.Show(this, $"Удалить задание «{selected.Name}»?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                var next = jobs.Where(job => job.Id != selected.Id).ToList();
                SaveJobs(next, next.FirstOrDefault()?.Id);
            }
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Импорт заданий…", null, (_, _) => Import());
        var export = menu.Items.Add("Экспорт заданий…", null, (_, _) => Export());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("История файлов", null, (_, _) => OpenHistory(Selected));
        menu.Items.Add("Журнал работы", null, (_, _) => OpenLog());
        menu.Opening += (_, _) =>
        {
            duplicate.Enabled = delete.Enabled = Selected is not null;
            export.Enabled = jobs.Count > 0;
        };
        more.Click += (_, _) => menu.Show(more, Point.Empty, ToolStripDropDownDirection.AboveRight);
        more.Disposed += (_, _) => menu.Dispose();
    }

    private void Import()
    {
        using var dialog = new OpenFileDialog { Filter = "Задания Folder Relay (*.json)|*.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        try
        {
            var imported = store.ReadExport(dialog.FileName);
            if (imported.Any(job => job is null || string.IsNullOrWhiteSpace(job.Name) ||
                    string.IsNullOrWhiteSpace(job.Left) || string.IsNullOrWhiteSpace(job.Right) ||
                    job.Include is null || job.Exclude is null || !Enum.IsDefined(job.Mode)))
                throw new IOException("Файл содержит некорректные задания.");
            var copies = imported.Select(job => job with { Id = Guid.NewGuid(), Trigger = Trigger.Manual }).ToList();
            if (copies.Count > 0)
                SaveJobs([.. jobs, .. copies], copies[0].Id);
        }
        catch (Exception ex) { Fail(ex); }
    }

    private void Export()
    {
        using var dialog = new SaveFileDialog { Filter = "Задания Folder Relay (*.json)|*.json", FileName = "folder-relay-jobs.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        try { store.Export(dialog.FileName, jobs); }
        catch (Exception ex) { Fail(ex); }
    }

    private void OpenHistory(Job? job)
    {
        try
        {
            var selected = job is null ? store.History : Path.Combine(store.History, job.Id.ToString("N"));
            if (!Directory.Exists(selected))
                selected = store.History;
            Directory.CreateDirectory(selected);
            Process.Start(new ProcessStartInfo(selected) { UseShellExecute = true });
        }
        catch (Exception ex) { Fail(ex); }
    }

    private void OpenLog()
    {
        try
        {
            if (!File.Exists(store.LogPath))
                File.WriteAllText(store.LogPath, "");
            Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { store.LogPath } });
        }
        catch (Exception ex) { Fail(ex); }
    }

    private void Record(string message)
    {
        try { store.Log(message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { status.Text += $" · Журнал недоступен: {ex.Message}"; }
    }

    private void Fail(Exception ex, bool show = true)
    {
        status.Text = ex.Message;
        Record(ex.Message);
        if (show)
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private static string Describe(Row row, Change action, bool chosen) => action switch
    {
        Change.ToRight => "Копировать →",
        Change.ToLeft => "← Копировать",
        Change.DeleteRight => "Удалить справа",
        Change.DeleteLeft => "Удалить слева",
        Change.MoveRight => row.IsRename ? "Переименовать справа" : "Переместить справа",
        Change.MoveLeft => row.IsRename ? "Переименовать слева" : "Переместить слева",
        Change.Conflict => "Конфликт",
        _ => chosen ? "Пропустить" : "Без операции"
    };

    internal static Button ButtonFor(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, MinimumSize = new Size(85, 35), FlatStyle = FlatStyle.Flat,
            Padding = new Padding(9, 0, 9, 0), Margin = new Padding(0, 5, 7, 3)
        };
        StyleButton(button, primary);
        return button;
    }

    private static void StyleButton(Button button, bool primary)
    {
        button.BackColor = primary ? Blue : Color.White;
        button.ForeColor = primary ? Color.White : Ink;
        button.FlatAppearance.BorderColor = primary ? Blue : Line;
    }

    private static Label TextLabel(string text, float size, FontStyle style, Color color) =>
        new() { Text = text, Font = new Font("Segoe UI", size, style), AutoSize = true, ForeColor = color };

    private void RebuildAutomation(bool firstRun)
    {
        foreach (var id in automations.Keys.ToArray())
            if (!jobs.Any(job => job == automations[id].Job))
            {
                automations[id].Dispose();
                automations.Remove(id);
            }

        foreach (var job in jobs.Where(job => job.Trigger != Trigger.Manual))
            automations.TryAdd(job.Id, new Automation(job, firstRun));
    }

    private async void AutomationTick()
    {
        if (active is not null || closeWhenFinished)
            return;
        foreach (var state in automations.Values)
            state.Poll(engine, store.Path);
        var due = automations.Values.Where(state => state.ShouldRun)
            .OrderBy(state => state.LastRun).FirstOrDefault();
        if (due is null)
            return;
        due.Begin();
        if (Selected?.Id == due.Job.Id)
            ClearPlan();
        await Run(due.Job, async (token, progress) =>
        {
            var result = await Task.Run(() =>
            {
                var snapshot = engine.Analyze(due.Job, token, progress);
                return engine.Apply(snapshot, new Dictionary<string, Change>(), true, token, progress);
            }, token);
            Report(due.Job, result, true);
        }, automatic: true);
    }
}

