namespace CodexStatusbar;

// Isolated synthetic host for manual pointer testing; no tray, IPC, or installed instance is touched.
internal sealed class TpsHoverInteractionProbe : Form
{
    private readonly TokenStripForm _strip = new();
    private readonly AgentHoverController _hover;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 50 };
    private TokenSnapshot _snapshot;
    private int _session;
    private readonly Label _status = new() { Location = new Point(30, 160), AutoSize = true };
    internal TpsHoverInteractionProbe()
    {
        Text = "TPS hover isolated probe"; StartPosition = FormStartPosition.Manual;
        Bounds = new Rectangle(100, 100, 1000, 700);
        BackColor = Color.FromArgb(245, 245, 245);
        _hover = new AgentHoverController(_strip);
        var switchButton = new Button { Text = "切换测试会话", Location = new Point(30, 90), AutoSize = true };
        void SwitchSession()
        {
            _session++; _snapshot = Snapshot(); _hover.Observe(_snapshot);
            _strip.SetPresentation(OverlayPresentationBuilder.Create(_snapshot, DisplayField.Tps, DisplayField.Total, DisplayFieldRules.PrimaryStripMask));
        }
        switchButton.Click += (_, _) => SwitchSession();
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.F6) SwitchSession(); };
        Controls.Add(switchButton);
        Controls.Add(_status);
        _snapshot = Snapshot();
        Shown += (_, _) => Setup();
        _timer.Tick += (_, _) => { _hover.Tick(Handle, _snapshot, OverlayThemePalette.For(OverlayThemeKind.Light), Screen.FromControl(this).WorkingArea, 96, 100);
            _status.Text = $"Main: {_strip.TpsScreenBounds()}\nChild: {_strip.ChildTpsScreenBounds()}\nAgents: {_strip.ChildAgentScreenBounds()}\nSession: {_snapshot.ThreadId}\nWindows: {string.Join(", ", Application.OpenForms.Cast<Form>().Where(f => f.Visible).Select(f => f.GetType().Name + ":" + f.AccessibleDescription))}"; };
        FormClosed += (_, _) => { _timer.Dispose(); _hover.Dispose(); _strip.Dispose(); };
    }
    private TokenSnapshot Snapshot() => new("probe-" + _session, "", 100, 80, 20, 20, 0, 0, 1000, DateTime.UtcNow,
        Tps: _session == 0 ? 100 : 20, Model: "gpt-6.1-sol", AgentSpeeds: AgentHoverTests.Samples(3),
        SpeedSample: new LocalSpeedSample("sample-main", "turn", "root", "gpt-6.1-sol", _session == 0 ? 100 : 20, 1000, DateTime.UtcNow));
    private void Setup()
    {
        _strip.SetPresentation(OverlayPresentationBuilder.Create(_snapshot, DisplayField.Tps, DisplayField.Total, DisplayFieldRules.PrimaryStripMask));
        var area = new IntRect(Left, Top, Width, Height);
        var host = new CodexWindowInfo(Handle, area, area, null, area, 96, default);
        var layout = TopBarDockTracker.CalculateLayout(host, new(Left + 100, Top + 45, 760, 24), _strip.MeasureCapsuleWidthsDip(96), 100, out var variant);
        if (layout is null) throw new InvalidOperationException("No probe strip layout");
        _strip.ApplyLayout(layout); _strip.SetCapsuleVariant(variant); _strip.Show();
        _hover.Observe(_snapshot); _timer.Start();
    }
}
