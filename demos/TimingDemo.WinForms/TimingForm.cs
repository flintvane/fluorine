using Fluorine;

namespace TimingDemo;

// A WinForms form that shows the same TimingData as the WPF window of
// demos/TimingDemo: the seconds since the form started, the number of
// Fetch clicks, and three panels. The first two show the permissive
// approach (RunAfter) and the prohibitive approach (RunNotBefore); the
// third shows the conditional timer, steered by the Run timer check box.
//
// The form does not attach or bind in its constructor. The WinForms
// synchronisation context is installed when the message loop starts, so
// OnLoad attaches the WinFormsScheduler, creates the model on it and binds
// the labels. Each label is bound by a reaction of the FormsReactor, which
// reads one property of the model and writes the label's text with
// BindText.
//
// Fetch increases Clicks, and both panel reactions read Clicks. The checkbox
// writes Run, which the conditional timer reads.
public sealed class TimingForm : Form
{
    readonly FormsReactor _forms;
    readonly Label _elapsed = new();
    readonly Label _clicks = new();
    readonly Label _permissiveSeconds = new();
    readonly Label _permissiveRuns = new();
    readonly Label _prohibitiveSeconds = new();
    readonly Label _prohibitiveRuns = new();
    readonly CheckBox _runTimer = new();
    readonly Label _timerRuns = new();
    readonly Button _fetch = new();
    TimingData _data = null!;
    bool _updatingCheckBox;

    public TimingForm()
    {
        WinFormsScheduler.AttachToCurrent();
        _forms = new();
        Text = "Timed runs — WinForms";
        Font = new Font("Segoe UI", 10);
        ClientSize = new Size(1000, 480);
        MinimumSize = new Size(820, 420);
        StartPosition = FormStartPosition.CenterScreen;
        BuildLayout();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        WinFormsScheduler.AttachToCurrent();
        _data = new TimingData();

        _forms.BindText(_elapsed, () => "Seconds since start: " + _data.ElapsedSeconds);
        _forms.BindText(_clicks, () => "Clicks: " + _data.Clicks);
        _forms.BindText(_permissiveSeconds, () => _data.PermissiveSeconds.ToString());
        _forms.BindText(_permissiveRuns, () => "Runs: " + _data.PermissiveRuns);
        _forms.BindText(_prohibitiveSeconds, () => _data.ProhibitiveSeconds.ToString());
        _forms.BindText(_prohibitiveRuns, () => "Runs: " + _data.ProhibitiveRuns);
        _forms.BindText(_timerRuns, () => "Runs: " + _data.TimerRuns);

        // The checkbox follows Run as well, so a change of Run from
        // elsewhere shows up in it.
        _forms.Add(() =>
        {
            var run = _data.Run;
            Reaction.Pause(() =>
            {
                _updatingCheckBox = true;
                _runTimer.Checked = run;
                _updatingCheckBox = false;
            });
        });
        _runTimer.CheckedChanged += RunTimer_CheckedChanged;
        _fetch.Click += Fetch_Click;
    }

    void Fetch_Click(object? sender, EventArgs e)
    {
        _data.Clicks++;
    }

    void RunTimer_CheckedChanged(object? sender, EventArgs e)
    {
        if (!_updatingCheckBox)
            _data.Run = _runTimer.Checked;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _forms.Dispose();
        base.Dispose(disposing);
    }

    void BuildLayout()
    {
        var outer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(16)
        };
        outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var intro = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 12),
            Text = "Two reactions show the seconds since this window started. Both read Clicks, which Fetch increases. They differ only in the timing call each one makes at the start of its run. The third panel shows a conditional timer."
        };
        outer.Controls.Add(intro, 0, 0);

        var header = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 12)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        StyleHeader(_elapsed, ContentAlignment.MiddleLeft);
        StyleHeader(_clicks, ContentAlignment.MiddleRight);
        header.Controls.Add(_elapsed, 0, 0);
        header.Controls.Add(_clicks, 1, 0);
        outer.Controls.Add(header, 0, 1);

        var panels = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0)
        };
        for (var i = 0; i < 3; i++)
            panels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        panels.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panels.Controls.Add(BuildPanel(
            "Permissive: RunAfter(5 s)",
            "Each run queues the next run five seconds later. A click brings that run forward, so the counter updates at least once every five seconds, and sooner when Fetch asks.",
            "Reaction.RunAfter(TimeSpan.FromSeconds(5));",
            _permissiveSeconds, _permissiveRuns,
            new Padding(0, 0, 6, 0)), 0, 0);
        panels.Controls.Add(BuildPanel(
            "Prohibitive: RunNotBefore(5 s)",
            "Each run holds the reaction back for five seconds and queues nothing. A click during the hold is remembered, so the counter updates at most once every five seconds, however often Fetch is clicked.",
            "Reaction.RunNotBefore(TimeSpan.FromSeconds(5));",
            _prohibitiveSeconds, _prohibitiveRuns,
            new Padding(6, 0, 6, 0)), 1, 0);
        panels.Controls.Add(BuildTimerPanel(), 2, 0);
        outer.Controls.Add(panels, 0, 2);

        var footer = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 12, 0, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "Try it: wait and watch the left counter tick every five seconds while the middle one stays put. Then click Fetch once, and a few times within five seconds. Tick Run timer to start the conditional timer."
        }, 0, 0);
        _fetch.Text = "Fetch";
        _fetch.AutoSize = true;
        _fetch.Padding = new Padding(16, 2, 16, 2);
        _fetch.MinimumSize = new Size(72, 0);
        _fetch.Margin = new Padding(8, 0, 0, 0);
        footer.Controls.Add(_fetch, 1, 0);
        outer.Controls.Add(footer, 0, 3);

        Controls.Add(outer);
    }

    static void StyleHeader(Label label, ContentAlignment align)
    {
        label.AutoSize = true;
        label.Dock = DockStyle.Fill;
        label.Font = new Font("Segoe UI", 13);
        label.TextAlign = align;
    }

    static Panel BuildFrame(Padding margin)
    {
        return new Panel
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(12),
            Margin = margin
        };
    }

    static Label Title(string text) => new()
    {
        AutoSize = true,
        Dock = DockStyle.Top,
        Font = new Font("Segoe UI", 11, FontStyle.Bold),
        Text = text
    };

    static Label Explanation(string text) => new()
    {
        AutoSize = true,
        Dock = DockStyle.Top,
        ForeColor = Color.DimGray,
        Margin = new Padding(0, 6, 0, 12),
        Padding = new Padding(0, 6, 0, 6),
        Text = text
    };

    static Control BuildPanel(string title, string explanation, string code,
        Label seconds, Label runs, Padding margin)
    {
        var frame = BuildFrame(margin);
        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false
        };

        stack.Controls.Add(Title(title));
        var text = Explanation(explanation);
        text.Dock = DockStyle.None;
        stack.Controls.Add(text);
        stack.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Consolas", 9.5f),
            Margin = new Padding(3, 0, 3, 12),
            Text = code
        });
        seconds.AutoSize = true;
        seconds.Font = new Font("Segoe UI", 24, FontStyle.Bold);
        stack.Controls.Add(seconds);
        stack.Controls.Add(new Label
        {
            AutoSize = true,
            Text = "Seconds since start, as of the last run of this reaction."
        });
        runs.AutoSize = true;
        runs.Margin = new Padding(3, 8, 3, 0);
        stack.Controls.Add(runs);

        // Wrap long texts at the panel width.
        stack.SizeChanged += (_, _) =>
        {
            var width = Math.Max(80, stack.ClientSize.Width - 8);
            text.MaximumSize = new Size(width, 0);
            foreach (Control c in stack.Controls)
                if (c is Label l && l != seconds)
                    l.MaximumSize = new Size(width, 0);
        };

        frame.Controls.Add(stack);
        return frame;
    }

    Control BuildTimerPanel()
    {
        var frame = BuildFrame(new Padding(6, 0, 0, 0));
        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false
        };

        stack.Controls.Add(Title("Conditional timer"));
        var text = Explanation("The timer is steered by a single boolean. When set the reaction requeues. This stops and starts a timer automatically.");
        text.Dock = DockStyle.None;
        stack.Controls.Add(text);
        stack.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Consolas", 9.5f),
            Margin = new Padding(3, 0, 3, 12),
            Text = "if (Run) Reaction.RunAfter(...);"
        });
        _runTimer.Text = "Run timer";
        _runTimer.AutoSize = true;
        _runTimer.Margin = new Padding(3, 8, 3, 0);
        stack.Controls.Add(_runTimer);
        _timerRuns.AutoSize = true;
        _timerRuns.Margin = new Padding(3, 8, 3, 0);
        stack.Controls.Add(_timerRuns);

        stack.SizeChanged += (_, _) =>
        {
            text.MaximumSize = new Size(Math.Max(80, stack.ClientSize.Width - 8), 0);
        };

        frame.Controls.Add(stack);
        return frame;
    }
}
