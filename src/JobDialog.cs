namespace FolderRelay;

internal sealed class JobDialog : Form
{
    private readonly TextBox name = new();
    private readonly TextBox left = new();
    private readonly TextBox right = new();
    private readonly ComboBox mode = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox trigger = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox delete = new() { AutoSize = true };
    private readonly CheckBox hidden = new() { Text = "Включать скрытые и системные файлы", AutoSize = true };
    private readonly TextBox include = new() { Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly TextBox exclude = new() { Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly NumericUpDown interval = new() { Minimum = 1, Maximum = 10080, Width = 90 };
    private readonly Job original;
    public Job? Value { get; private set; }

    public JobDialog(Job? job)
    {
        original = job ?? new Job();
        Text = job is null ? "Новое задание" : "Настройки задания";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(685, 628);
        MinimumSize = new Size(650, 625);
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(245, 248, 252);
        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(17, 14, 17, 10) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 143));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 97));
        Controls.Add(fields);

        name.Text = original.Name;
        left.Text = original.Left;
        right.Text = original.Right;
        include.Text = original.Include;
        exclude.Text = original.Exclude;
        delete.Checked = original.Delete;
        hidden.Checked = original.IncludeHidden;
        mode.Items.AddRange(["Двусторонняя синхронизация", "Резервная копия слева направо"]);
        mode.SelectedIndex = (int)original.Mode;
        trigger.Items.AddRange(Enum.GetValues<Trigger>().Select(value => (object)TriggerName(value)).ToArray());
        trigger.SelectedIndex = (int)original.Trigger;
        interval.Value = Math.Clamp(original.Interval, 1, 10080);

        var leftBrowse = MainForm.ButtonFor("Обзор…");
        var rightBrowse = MainForm.ButtonFor("Обзор…");
        leftBrowse.Click += (_, _) => Browse(left);
        rightBrowse.Click += (_, _) => Browse(right);
        Field("Название", name, 39);
        Field("Левая папка", left, 42, leftBrowse);
        Field("Правая папка", right, 42, rightBrowse);
        Wide(@"USB по метке тома: =МЕТКА:\Папка. Путь от приложения: .\Папка.", 30);
        Field("Режим", mode, 38);
        Check(delete);
        Check(hidden);
        Field("Включать", include, 55);
        Field("Исключать", exclude, 55);
        Wide("Маски по одной на строку, например *.docx или Cache/**.", 28);
        Field("Автозапуск", trigger, 38);

        var period = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        period.Controls.Add(interval);
        period.Controls.Add(new Label { Text = "минут", AutoSize = true, Margin = new Padding(5, 6, 0, 0) });
        Field("Интервал", period, 34);

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, WrapContents = false
        };
        var save = MainForm.ButtonFor("Сохранить", true);
        var cancel = MainForm.ButtonFor("Отмена");
        cancel.DialogResult = DialogResult.Cancel;
        buttons.Controls.AddRange([save, cancel]);
        int footer = AddRow(49);
        fields.Controls.Add(buttons, 0, footer);
        fields.SetColumnSpan(buttons, 3);

        void Update()
        {
            delete.Text = mode.SelectedIndex == (int)Mode.Backup ?
                "Удалять лишние файлы справа (зеркало)" : "Переносить удаления на другую сторону";
            interval.Enabled = trigger.SelectedIndex == (int)Trigger.Interval;
        }

        mode.SelectedIndexChanged += (_, _) => Update();
        trigger.SelectedIndexChanged += (_, _) => Update();
        Update();
        save.Click += (_, _) => Save();
        AcceptButton = save;
        CancelButton = cancel;

        int AddRow(float height)
        {
            int index = fields.RowCount++;
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            return index;
        }

        void Field(string label, Control control, int height, Button? browse = null)
        {
            int index = AddRow(height);
            fields.Controls.Add(new Label
            {
                Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 0, 4)
            }, 0, index);
            control.AccessibleName = label;
            control.Anchor = control is TextBox { Multiline: true } or FlowLayoutPanel ?
                AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right :
                AnchorStyles.Left | AnchorStyles.Right;
            fields.Controls.Add(control, 1, index);
            if (browse is null)
                fields.SetColumnSpan(control, 2);
            else
                fields.Controls.Add(browse, 2, index);
        }

        void Wide(string message, int height)
        {
            var label = new Label
            {
                Text = message, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Color.FromArgb(72, 94, 122)
            };
            fields.Controls.Add(label, 0, AddRow(height));
            fields.SetColumnSpan(label, 3);
        }

        void Check(CheckBox box)
        {
            fields.Controls.Add(box, 1, AddRow(27));
            fields.SetColumnSpan(box, 2);
        }
    }

    public static string TriggerName(Trigger value) => value switch
    {
        Trigger.Startup => "При открытии приложения",
        Trigger.Connection => "При появлении обеих папок",
        Trigger.Interval => "По интервалу",
        Trigger.OnChange => "При изменениях в папках",
        _ => "Ручной запуск"
    };

    private void Save()
    {
        if (string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(left.Text) ||
            string.IsNullOrWhiteSpace(right.Text))
        {
            MessageBox.Show(this, "Введите название и укажите обе папки.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Value = original with
        {
            Name = name.Text.Trim(), Left = left.Text.Trim(), Right = right.Text.Trim(),
            Mode = (Mode)mode.SelectedIndex, Delete = delete.Checked, IncludeHidden = hidden.Checked,
            Include = include.Text.Trim(), Exclude = exclude.Text.Trim(),
            Trigger = (Trigger)trigger.SelectedIndex, Interval = (int)interval.Value
        };
        DialogResult = DialogResult.OK;
    }

    private void Browse(TextBox box)
    {
        using var picker = new FolderBrowserDialog { Description = "Выберите папку задания", UseDescriptionForTitle = true };
        try { picker.InitialDirectory = Paths.Resolve(box.Text, AppContext.BaseDirectory).Path; }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException) { }
        if (picker.ShowDialog(this) != DialogResult.OK)
            return;
        try
        {
            var full = Paths.Resolve(picker.SelectedPath, AppContext.BaseDirectory).Path;
            var root = Path.GetPathRoot(full)!;
            var drive = new DriveInfo(root);
            if (drive.DriveType == DriveType.Removable && !string.IsNullOrWhiteSpace(drive.VolumeLabel))
                box.Text = $"={drive.VolumeLabel}:\\{full[root.Length..]}";
            else
                box.Text = full;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
