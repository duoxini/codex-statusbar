using System.Runtime.InteropServices;

namespace CodexStatusbar;

// Pointer sampling is necessary because the strip itself deliberately remains click-through.
internal sealed class AgentHoverState
{
    private long? _entered, _left;
    public bool Open { get; private set; }
    internal bool Sample(bool enabled, bool overAnchor, bool overPanel, long now, bool immediate = false)
    {
        if (!enabled) { Reset(); return false; }
        if (overAnchor || Open && overPanel)
        {
            _left = null;
            _entered ??= now;
            if (!Open && (immediate || now - _entered >= 250)) Open = true;
        }
        else
        {
            _entered = null;
            if (Open) { _left ??= now; if (now - _left >= 220) Reset(); }
        }
        return Open;
    }
    internal void Reset() { Open = false; _entered = _left = null; }
}

internal static class AgentPopupLayout
{
    internal static Rectangle Calculate(Rectangle anchor, Rectangle area, int count, float factor)
    {
        if (anchor.IsEmpty || area.Width < 80 || area.Height < 80 || count <= 0) return Rectangle.Empty;
        var margin = PopupChrome.Inset(factor);
        var width = Math.Min((int)Math.Ceiling(340 * factor), area.Width - 2 * margin);
        var preferredHeight = (int)Math.Ceiling((48 + 56 * Math.Min(8, count) + (count > 8 ? 32 : 0)) * factor);
        var gap = (int)Math.Ceiling(4 * factor);
        var below = area.Bottom - margin - anchor.Bottom - gap;
        var above = anchor.Top - gap - area.Top - margin;
        var openAbove = below < preferredHeight && above > below;
        var height = Math.Min(preferredHeight, openAbove ? above : below);
        if (width < 200 * factor || height < (count > 1 ? 136 : 104) * factor) return Rectangle.Empty;
        var x = Math.Clamp(anchor.Left, area.Left + margin, area.Right - margin - width);
        var y = openAbove ? anchor.Top - gap - height : anchor.Bottom + gap;
        return new Rectangle(x, y, width, height);
    }
}

internal sealed class AgentHoverController : IDisposable
{
    private enum TargetKind { MainSpeed, ChildSpeed, AgentList, Usage, ContextQuota }

    private readonly record struct HoverTarget(TargetKind Kind, StripIcon Icon = default, string? AgentId = null)
    {
        internal bool IsDetail => Kind is TargetKind.Usage or TargetKind.ContextQuota;
    }

    private readonly TokenStripForm _strip;
    private readonly AgentHoverState _hover = new(), _rowHover = new();
    private readonly TpsHistoryStore _history = new();
    private AgentDetailsForm? _panel;
    private TpsHistoryPopup? _chart;
    private MetricDetailPopup? _detail;
    private HoverTarget? _target;
    private AgentThreadSpeed? _rowAgent;
    private string? _session;
    private long _warmUntil = -1;
    private Rectangle _dismissedRegion;
    private TokenSnapshot? _detailSnapshot;
    private MetricDetailContent? _detailContent;
    private long _detailSecond;

    internal AgentHoverController(TokenStripForm strip) => _strip = strip;
    internal void Observe(TokenSnapshot snapshot) => _history.Observe(snapshot, DateTime.UtcNow);

    internal void Tick(IntPtr host, TokenSnapshot? snapshot, OverlayThemePalette palette,
        Rectangle area, uint dpi, int scale)
    {
        if (snapshot is null || !_strip.Visible || _strip.IsEditMode || GetForegroundWindow() != host)
        {
            Reset();
            return;
        }
        var pointer = Cursor.Position;
        if (!_strip.Bounds.Contains(pointer) && _target is null && _dismissedRegion.IsEmpty) return;
        SamplePointer(snapshot, palette, area, dpi, scale, pointer, Environment.TickCount64,
            (GetAsyncKeyState(0x1B) & 0x8001) != 0, PointerInput.ReadPressedButtons() != PointerButtons.None);
    }

    internal void SamplePointer(TokenSnapshot snapshot, OverlayThemePalette palette, Rectangle area, uint dpi,
        int scale, Point pointer, long tick, bool dismiss = false, bool pressed = false)
    {
        if (_session != snapshot.ThreadId)
        {
            Reset();
            _session = snapshot.ThreadId;
        }

        var overPopup = Over(_panel, pointer) || Over(_chart, pointer) || Over(_detail, pointer);
        var overStrip = _strip.Bounds.Contains(pointer);
        if (!overStrip && !overPopup && _target is null && _dismissedRegion.IsEmpty) return;

        if (dismiss)
        {
            var dismissed = _strip.Bounds;
            foreach (var popup in new Form?[] { _panel, _chart, _detail })
                if (popup is { Visible: true }) dismissed = Rectangle.Union(dismissed, popup.Bounds);
            Reset();
            _dismissedRegion = dismissed;
            return;
        }
        if (!_dismissedRegion.IsEmpty)
        {
            if (_dismissedRegion.Contains(pointer)) return;
            _dismissedRegion = Rectangle.Empty;
        }
        if (pressed && !overPopup)
        {
            Reset();
            return;
        }

        var hovered = overStrip ? FindTarget(pointer, snapshot) : null;
        if (hovered is { } next && _target != next)
        {
            var open = _hover.Open;
            if (_target is not { IsDetail: true } || !next.IsDetail) ClosePopups();
            else if (!open) _hover.Reset();
            _target = next;
            if (open) _warmUntil = tick + 350;
        }
        if (_target is not { } target) return;

        var anchor = Anchor(target);
        if (anchor.IsEmpty || !TargetAvailable(target, snapshot))
        {
            ClosePopups();
            _strip.SetHoveredMetric(Rectangle.Empty);
            return;
        }

        var onAnchor = hovered == target;
        if (!_hover.Sample(true, onAnchor, overPopup, tick, immediate: tick <= _warmUntil))
        {
            if (!onAnchor) ClosePopups();
            _strip.SetHoveredMetric(onAnchor ? anchor : Rectangle.Empty);
            return;
        }

        var factor = (dpi == 0 ? 96 : dpi) / 96f * scale / 100f;
        var visible = target.Kind switch
        {
            TargetKind.AgentList => ShowAgents(snapshot, palette, anchor, area, factor, pointer, tick),
            TargetKind.Usage or TargetKind.ContextQuota => ShowDetail(target, snapshot, palette, anchor, area, factor),
            _ => ShowChart(snapshot, target.AgentId ?? snapshot.ThreadId, SpeedTitle(target, snapshot), palette, factor,
                TpsHistoryPopup.CalculateBounds(anchor, area, factor, _chart?.ShowingHistory == true))
        };
        if (!visible) ClosePopups();
        else if (onAnchor || overPopup) _warmUntil = tick + 350;
        _strip.SetHoveredMetric(visible ? anchor : Rectangle.Empty);
    }

    private HoverTarget? FindTarget(Point pointer, TokenSnapshot snapshot)
    {
        if (_strip.TpsScreenBounds().Contains(pointer))
            return snapshot.Source == "unbound" ? null : new(TargetKind.MainSpeed);
        if (_strip.ChildAgentScreenBounds().Contains(pointer) && snapshot.AgentSpeeds is { Count: > 0 } agents)
        {
            var primary = AgentSpeedMonitor.PrimaryIndex(agents);
            return primary >= 0 && _strip.ChildTpsScreenBounds().Contains(pointer)
                ? new(TargetKind.ChildSpeed, AgentId: agents[primary].ThreadId) : new(TargetKind.AgentList);
        }
        return _strip.DetailAt(pointer) is { } hit
            ? new(hit.Kind == MetricDetailKind.Usage ? TargetKind.Usage : TargetKind.ContextQuota, hit.Icon)
            : null;
    }

    private Rectangle Anchor(HoverTarget target) => target.Kind switch
    {
        TargetKind.MainSpeed => _strip.TpsScreenBounds(),
        TargetKind.ChildSpeed => _strip.ChildTpsScreenBounds(),
        TargetKind.AgentList => _strip.ChildAgentScreenBounds(),
        _ => _strip.DetailScreenBounds(target.Icon)
    };

    private static bool TargetAvailable(HoverTarget target, TokenSnapshot snapshot) => target.Kind switch
    {
        TargetKind.AgentList => snapshot.AgentSpeeds is { Count: > 0 },
        TargetKind.ChildSpeed => snapshot.AgentSpeeds is { } agents && AgentSpeedMonitor.PrimaryIndex(agents) is var primary
            && primary >= 0 && agents[primary].ThreadId == target.AgentId,
        _ => true
    };

    private static string SpeedTitle(HoverTarget target, TokenSnapshot snapshot) => target.Kind switch
    {
        TargetKind.ChildSpeed => snapshot.AgentSpeeds!.First(agent => agent.ThreadId == target.AgentId).Name + " TPS",
        _ => snapshot.Source == "cloud-ipc" ? "云端正文 TPS" : "主代理 TPS"
    };

    private bool ShowAgents(TokenSnapshot snapshot, OverlayThemePalette palette, Rectangle anchor,
        Rectangle area, float factor, Point pointer, long tick)
    {
        var agents = snapshot.AgentSpeeds!;
        var card = AgentPopupLayout.Calculate(anchor, area, agents.Count, factor);
        if (card.IsEmpty) return false;

        _panel ??= new AgentDetailsForm();
        _panel.UpdateContent(agents, palette, factor);
        var outer = AgentDetailsForm.OuterBounds(card, factor);
        if (_panel.Bounds != outer) _panel.Bounds = outer;
        if (!_panel.Visible) { _panel.Show(); _panel.RaiseWithoutActivation(); }

        var onChart = Over(_chart, pointer);
        var row = onChart ? null : _panel.SpeedAt(pointer);
        var switchRow = row is { } hit && hit.Agent.ThreadId != _rowAgent?.ThreadId;
        var chartOpen = _rowHover.Open;
        if (switchRow)
        {
            _rowAgent = row!.Value.Agent;
            _rowHover.Reset();
            _chart?.SetView(false);
        }

        if (_rowAgent is { } selected && agents.Any(agent => agent.ThreadId == selected.ThreadId) &&
            _rowHover.Sample(true, row is not null, onChart, tick, immediate: switchRow && chartOpen) &&
            ShowChart(snapshot, selected.ThreadId, selected.Name + " TPS", palette, factor,
                TpsHistoryPopup.CalculateDetailsBounds(_panel.Bounds, area, factor, _chart?.ShowingHistory == true)))
            return true;

        _chart?.Hide();
        return true;
    }

    private bool ShowChart(TokenSnapshot snapshot, string agent, string title, OverlayThemePalette palette,
        float factor, Rectangle bounds)
    {
        if (bounds.IsEmpty) return false;
        _chart ??= new TpsHistoryPopup();
        var now = DateTime.UtcNow;
        if (_chart.Bounds != bounds) _chart.Bounds = bounds;
        _chart.UpdateContent(title, _history.Read(snapshot.ThreadId, agent, now), palette, factor, now);
        if (!_chart.Visible) { _chart.Show(); _chart.RaiseWithoutActivation(); }
        return true;
    }

    private bool ShowDetail(HoverTarget target, TokenSnapshot snapshot, OverlayThemePalette palette, Rectangle anchor,
        Rectangle area, float factor)
    {
        var kind = target.Kind == TargetKind.Usage ? MetricDetailKind.Usage : MetricDetailKind.ContextQuota;
        var now = DateTimeOffset.UtcNow;
        var second = now.ToUnixTimeSeconds();
        if (!ReferenceEquals(_detailSnapshot, snapshot) || _detailContent?.Kind != kind || _detailSecond != second)
        {
            _detailContent = MetricDetailContent.Create(kind, snapshot, now);
            _detailSnapshot = snapshot;
            _detailSecond = second;
        }
        var bounds = MetricDetailPopup.CalculateBounds(anchor, area, _detailContent, factor);
        if (bounds.IsEmpty) return false;
        _detail ??= new MetricDetailPopup();
        if (_detail.Bounds != bounds) _detail.Bounds = bounds;
        _detail.UpdateContent(_detailContent, palette, factor);
        if (!_detail.Visible) { _detail.Show(); _detail.RaiseWithoutActivation(); }
        return true;
    }

    private static bool Over(Form? panel, Point pointer) => panel is { Visible: true } && panel.Bounds.Contains(pointer);

    private void ClosePopups()
    {
        _hover.Reset();
        _rowHover.Reset();
        _panel?.Hide();
        _chart?.Hide();
        _detail?.Hide();
        _target = null;
        _rowAgent = null;
    }

    internal void Reset()
    {
        ClosePopups();
        _strip.SetHoveredMetric(Rectangle.Empty);
        _detailSnapshot = null;
        _detailContent = null;
        _dismissedRegion = Rectangle.Empty;
        _warmUntil = -1;
    }

    public void Dispose()
    {
        Reset();
        _panel?.Dispose();
        _chart?.Dispose();
        _detail?.Dispose();
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
// A separate non-owned, non-activating popup. Only this open panel accepts wheel/footer clicks;
// the strip stays transparent to input. No hooks or cross-process native ownership are used.
internal sealed class AgentDetailsForm : Form
{
    private IReadOnlyList<AgentThreadSpeed> _agents = [];
    private OverlayThemePalette _palette = OverlayThemePalette.For(OverlayThemeKind.Light);
    private float _factor = 1;
    private int _first;
    private bool _surfaceDirty=true;
    private long _ageSecond = -1;
    internal int FirstRow => _first;
    internal (AgentThreadSpeed Agent, Rectangle Bounds)? SpeedAt(Point screen)
    {
        for (var row = 0; row < VisibleRows && _first + row < _agents.Count; row++)
        {
            var rateWidth = Math.Min(122 * _factor, CardWidth * .4f);
            var bounds = Rectangle.Ceiling(new RectangleF(
                Left + ShadowInset + CardWidth - 16 * _factor - rateWidth,
                Top + ShadowInset + (42 + row * 56) * _factor, rateWidth, 24 * _factor));
            if (bounds.Contains(screen)) return (_agents[_first + row], bounds);
        }
        return null;
    }
    internal bool IsNonActivating => (GetWindowLong(Handle,-20) & 0x08000000) != 0;
    internal bool HasNativeOwner => GetWindow(Handle,4) != IntPtr.Zero;
    internal bool AcceptsMouseWithoutActivation()
    {
        var message=Message.Create(Handle,0x21,IntPtr.Zero,IntPtr.Zero);
        WndProc(ref message); return message.Result == new IntPtr(3);
    }
    private int ShadowInset => PopupChrome.Inset(_factor);
    private int CardWidth => Math.Max(1,ClientSize.Width-2*ShadowInset);
    private int CardHeight => Math.Max(1,ClientSize.Height-2*ShadowInset);
    private bool HasOverflow => _agents.Count > Math.Max(1, (int)((CardHeight - 48 * _factor) / (56 * _factor)));
    internal int VisibleRows => Math.Max(1, (int)((CardHeight - (48 + (HasOverflow ? 32 : 0)) * _factor) / (56 * _factor)));
    internal static Rectangle OuterBounds(Rectangle card,float factor)=>Rectangle.Inflate(card,PopupChrome.Inset(factor),PopupChrome.Inset(factor));
    internal bool IsAlphaLayered => (GetWindowLong(Handle,-20)&0x80000)!=0;
    internal bool HasClassicShadow => (GetClassLong(Handle,-26)&0x20000)!=0;
    internal bool LastSurfaceUploadSucceeded {get;private set;}
    internal AgentDetailsForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        // Use the native tool-window style to omit the taskbar button. WinForms' false setting
        // attaches a hidden native owner; the popup should remain genuinely non-owned.
        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        AccessibleName = "子代理独立速度";
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle = (p.ExStyle & ~0x40000) | 0x08000000 | 0x80 | 0x80000;
            p.ClassStyle &= ~0x20000; p.Parent = IntPtr.Zero; return p; }
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; } // MA_NOACTIVATE
        base.WndProc(ref m);
    }
    internal void RaiseWithoutActivation() => SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x200);
    internal void UpdateContent(IReadOnlyList<AgentThreadSpeed> agents, OverlayThemePalette palette, float factor)
    {
        agents=AgentSpeedMonitor.DisplayOrder(agents);
        var reset = !_agents.Select(a => a.ThreadId).SequenceEqual(agents.Select(a => a.ThreadId));
        if (_agents.SequenceEqual(agents) && _palette == palette && _factor == factor)
        {
            var second=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if(Visible&&second!=_ageSecond){_ageSecond=second;InvalidateSurface();}
            return;
        }
        _agents = agents; _palette = palette; _factor = factor;
        if (reset) _first = 0;
        ScrollRows(0);
        AccessibleDescription = "最近响应吞吐近似值，非解码速度；已结束行保留历史采样。"+string.Join("; ", agents.Select((a,i) =>
        {
            var reading = SpeedDisplay.Agent(a, DateTime.UtcNow);
            return $"#{i+1} {a.Name} {a.Model} {SpeedDisplay.Text(reading, a.Streaming)} {a.State} measured={reading.MeasuredUtc:o}";
        }));
        InvalidateSurface();
    }
    internal void ScrollRows(int delta)
    {
        _first = Math.Clamp(_first + delta, 0, Math.Max(0, _agents.Count - VisibleRows));
        InvalidateSurface();
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); ScrollRows(0); }
    private void InvalidateSurface(){_surfaceDirty=true;if(IsHandleCreated&&Visible)RefreshSurface();else Invalidate();}
    private void RefreshSurface()
    {
        if(!_surfaceDirty||!IsHandleCreated||Width<1||Height<1)return;
        using var bitmap=RenderPreview();LastSurfaceUploadSucceeded=AlphaPopupSurface.Upload(this,bitmap);
        if(LastSurfaceUploadSucceeded)_surfaceDirty=false;
    }
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);_surfaceDirty=true;RefreshSurface();}
    protected override void OnShown(EventArgs e){base.OnShown(e);RefreshSurface();}
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) RefreshSurface(); }
    protected override void OnMouseWheel(MouseEventArgs e) { ScrollRows(-Math.Sign(e.Delta) * 3); base.OnMouseWheel(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (HasOverflow && e.Button == MouseButtons.Left && e.Y-ShadowInset >= CardHeight - 40 * _factor)
            ScrollRows(e.X < ClientSize.Width / 2 ? -VisibleRows : VisibleRows);
        base.OnMouseDown(e);
    }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { RefreshSurface(); }
    internal Bitmap RenderPreview()
    {
        var bitmap = AlphaPopupSurface.Bitmap(Size);
        using var graphics = Graphics.FromImage(bitmap); DrawPanel(graphics); return bitmap;
    }
    private void DrawPanel(Graphics g)
    {
        PopupChrome.Draw(g, Size, _palette, _factor);
        var width=CardWidth;var height=CardHeight;
        using var normal = new Font("Segoe UI", 13 * _factor, FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", 12 * _factor, FontStyle.Regular, GraphicsUnit.Pixel);
        using var value = new Font("Segoe UI Semibold", 13 * _factor, FontStyle.Regular, GraphicsUnit.Pixel);
        using var border = new Pen(Color.FromArgb(22,_palette.Value), Math.Max(1, _factor));
        using var left = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap,
            LineAlignment = StringAlignment.Center };
        using var right = (StringFormat)left.Clone(); right.Alignment = StringAlignment.Far;
        var pad = 16 * _factor;
        void Text(string text, Font font, Color color, RectangleF rect, bool alignRight=false)
        { using var brush = new SolidBrush(color); g.DrawString(text,font,brush,rect,alignRight ? right : left); }
        Text("子代理",value,_palette.Value,new(pad,2*_factor,60*_factor,36*_factor));
        Text("最近响应速度 ≈",small,_palette.Label,new(width-pad-120*_factor,2*_factor,120*_factor,36*_factor),true);
        using(var badge=PopupChrome.Rounded(new(63*_factor,11*_factor,26*_factor,18*_factor),9*_factor))
        {
            using var badgeFill=new SolidBrush(Color.FromArgb(10,_palette.Value));g.FillPath(badgeFill,badge);
            using var centered=(StringFormat)left.Clone();centered.Alignment=StringAlignment.Center;
            using var countBrush=new SolidBrush(_palette.Label);
            g.DrawString(_agents.Count.ToString(),small,countBrush,new RectangleF(63*_factor,11*_factor,26*_factor,18*_factor),centered);
        }
        for (var row = 0; row < VisibleRows && _first + row < _agents.Count; row++)
        {
            var index = _first + row; var agent = _agents[index]; var y = (40 + row * 56) * _factor;
            g.DrawLine(border, pad, y, width - pad, y);
            var rateWidth = Math.Min(122 * _factor, width * .4f);
            var reading = SpeedDisplay.Agent(agent, DateTime.UtcNow);
            DesktopAgentAvatar.Draw(g,agent.ThreadId,new(pad+4*_factor,y+14*_factor,20*_factor,20*_factor),
                _palette.Background.GetBrightness()<=.5f);
            var textX=pad+40*_factor;
            var duplicate=_agents.Count(a=>a.Name==agent.Name)>1;
            Text(agent.Name+(duplicate ? $" #{index+1}" : ""),value,_palette.Value,
                new(textX,y+2*_factor,width-textX-pad-rateWidth-8*_factor,24*_factor));
            Text(SpeedDisplay.Text(reading, agent.Streaming),reading.Rate is null ? normal : value,
                reading.Rate is null ? _palette.Label : agent.Streaming ? _palette.Accent : _palette.Value,
                new(width-pad-rateWidth,y+2*_factor,rateWidth,24*_factor),true);
            var state=agent.State.Replace(" · 计时不足", "");
            Text($"{AgentSpeedMonitor.ModelLabel(agent.Model)} · {state}",small,_palette.Label,
                new(textX,y+26*_factor,width-textX-pad-(reading.MeasuredUtc is null?0:80*_factor),22*_factor));
            if(reading.MeasuredUtc is { } measured)
            {
                var seconds=Math.Max(0,(DateTime.UtcNow-measured).TotalSeconds);
                var age=seconds<60?$"{(int)seconds}秒":seconds<3600?$"{(int)(seconds/60)}分":$"{(int)(seconds/3600)}时";
                Text(age+"前测得",small,_palette.Label,new(width-pad-80*_factor,y+26*_factor,80*_factor,22*_factor),true);
            }
        }
        if(HasOverflow)
        {
            var footerY=height-40*_factor;
            g.DrawLine(border, pad, footerY, width - pad, footerY);
            Text("‹ 上页",small,_palette.Label,new(pad,footerY,width/2-pad,32*_factor));
            Text($"{_first+1}–{Math.Min(_agents.Count,_first+VisibleRows)}/{_agents.Count}  下页 ›",small,_palette.Label,
                new(width/2,footerY,width/2-pad,32*_factor),true);
        }
    }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h,int index);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h,uint command);
    [DllImport("user32.dll",EntryPoint="GetClassLongW")]private static extern uint GetClassLong(IntPtr h,int index);
}
