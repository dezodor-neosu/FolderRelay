namespace FolderRelay;

internal enum ProgressState { Idle, Running, Succeeded, Failed }

internal sealed class ProgressLabel : Label
{
    private static readonly Color Track = Color.FromArgb(255, 249, 218);
    private static readonly Color Fill = Color.FromArgb(255, 234, 151);
    private static readonly Color Success = Color.FromArgb(219, 243, 224);
    private static readonly Color Failure = Color.FromArgb(252, 221, 221);
    private readonly System.Windows.Forms.Timer animation = new() { Interval = 30 };
    private ProgressState state;
    private int completed;
    private int total;
    private int animationFrame;

    public ProgressLabel()
    {
        BackColor = Color.White;
        SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        animation.Tick += (_, _) =>
        {
            animationFrame = (animationFrame + 1) % 70;
            Invalidate();
        };
    }

    public bool IsRunning => state == ProgressState.Running;

    public void SetState(ProgressState next, int completed = 0, int total = 0)
    {
        state = next;
        this.completed = completed;
        this.total = total;
        BackColor = state switch
        {
            ProgressState.Running => Track,
            ProgressState.Succeeded => Success,
            ProgressState.Failed => Failure,
            _ => Color.White
        };
        bool animate = IsRunning && total == 0;
        if (animate && !animation.Enabled)
            animationFrame = 0;
        animation.Enabled = animate;
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        if (!IsRunning)
            return;

        using var brush = new SolidBrush(Fill);
        if (total > 0)
        {
            int width = (int)((long)ClientSize.Width * completed / total);
            e.Graphics.FillRectangle(brush, 0, 0, width, ClientSize.Height);
        }
        else
        {
            int width = ClientSize.Width / 4;
            int left = (ClientSize.Width + width) * animationFrame / 69 - width;
            e.Graphics.FillRectangle(brush, left, 0, width, ClientSize.Height);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            animation.Dispose();
        base.Dispose(disposing);
    }
}
