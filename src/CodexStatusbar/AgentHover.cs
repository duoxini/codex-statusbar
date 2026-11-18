using System.Runtime.InteropServices;
using System.Drawing.Drawing2D;

namespace CodexStatusbar;

// Pointer sampling is necessary because the strip itself deliberately remains click-through.
internal sealed class AgentHoverState
{
    private long? _entered, _left;
    public bool Open { get; private set; }
    internal bool Sample(bool enabled, bool overAnchor, bool overPanel, long now)
    {
        if (!enabled) { Reset(); return false; }
        if (overAnchor || Open && overPanel)
        {
            _left = null;
            _entered ??= now;
            if (!Open && now - _entered >= 300) Open = true;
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
        var margin = (int)Math.Ceiling(8 * factor);
        var width = Math.Min((int)Math.Ceiling(340 * factor), area.Width - 2 * margin);
        var height = Math.Min((int)Math.Ceiling((48 + 56 * Math.Min(8, count) + (count > 8 ? 32 : 0)) * factor), area.Height - 2 * margin);
        if (width < 200 * factor || height < (count > 1 ? 136 : 104) * factor) return Rectangle.Empty;
        var x = Math.Clamp(anchor.Left, area.Left + margin, area.Right - margin - width);
        var gap = (int)Math.Ceiling(4 * factor);
        var y = anchor.Bottom + gap;
        if (y + height > area.Bottom - margin && anchor.Top - area.Top > area.Bottom - anchor.Bottom)
            y = anchor.Top - gap - height;
        y = Math.Clamp(y, area.Top + margin, area.Bottom - margin - height);
        return new Rectangle(x, y, width, height);
    }
}

internal sealed class AgentHoverController : IDisposable
{
    private readonly TokenStripForm _strip;
    private readonly AgentHoverState _state = new(), _chartState = new();
    private readonly TpsHistoryStore _history = new();
    private AgentDetailsForm? _panel;
    private TpsHistoryPopup? _chart;
    private string? _chartAgent, _session;
    private string _chartTitle = "";
    private Rectangle _chartAnchor;
    private bool _chartFromDetails;
    private Rectangle _dismissedRegion;
    internal AgentHoverController(TokenStripForm strip) => _strip = strip;
    internal void Observe(TokenSnapshot snapshot) => _history.Observe(snapshot, DateTime.UtcNow);
    internal void Tick(IntPtr host, TokenSnapshot? snapshot, OverlayThemePalette palette,
        Rectangle area, uint dpi, int scale)
    {
        if (_session != snapshot?.ThreadId) { Reset(); _session = snapshot?.ThreadId; }
        if (!_strip.Visible || snapshot is null || GetForegroundWindow() != host)
        { Reset(); return; }
        var pointer = Cursor.Position;
        if ((GetAsyncKeyState(0x1B) & 0x8001) != 0)
        {
            _dismissedRegion = _strip.Bounds;
            if (_panel is { Visible: true }) _dismissedRegion = Rectangle.Union(_dismissedRegion, _panel.Bounds);
            if (_chart is { Visible: true }) _dismissedRegion = Rectangle.Union(_dismissedRegion, _chart.Bounds);
            Reset(); return;
        }
        if (!_dismissedRegion.IsEmpty)
        {
            if (_dismissedRegion.Contains(pointer)) return;
            _dismissedRegion = Rectangle.Empty;
        }
        var overChart = _chart is { Visible: true } && _chart.Bounds.Contains(pointer);
        var overPanel = _panel is { Visible: true } && _panel.Bounds.Contains(pointer);
        if (PointerInput.ReadPressedButtons() != PointerButtons.None && !overPanel && !overChart)
        { Reset(); return; }
        var factor = (dpi == 0 ? 96 : dpi) / 96f * scale / 100f;
        var agents = snapshot.AgentSpeeds;
        var anchor = _strip.ChildAgentScreenBounds();
        var childTps = _strip.ChildTpsScreenBounds();
        if (agents is { Count: > 0 } && !anchor.IsEmpty &&
            _state.Sample(true, anchor.Contains(pointer) && !childTps.Contains(pointer), overPanel || overChart && _chartFromDetails, Environment.TickCount64))
        {
            var bounds = AgentPopupLayout.Calculate(anchor, area, agents.Count, factor);
            if (!bounds.IsEmpty)
            {
                _panel ??= new AgentDetailsForm();
                _panel.UpdateContent(agents, palette, factor);
                var outer = AgentDetailsForm.OuterBounds(bounds, factor);
                if (_panel.Bounds != outer) _panel.Bounds = outer;
                if (!_panel.Visible) { _panel.Show(); _panel.RaiseWithoutActivation(); }
            }
            else { _state.Reset(); _panel?.Hide(); }
        }
        else { _panel?.Hide(); if (agents is not { Count: > 0 }) _state.Reset(); }

        string? target = null;
        var title = "主代理 TPS";
        var fromDetails = false;
        var targetAnchor = _strip.TpsScreenBounds();
        if (!overChart && targetAnchor.Contains(pointer)) target = snapshot.ThreadId;
        else if (!overChart && childTps.Contains(pointer) && agents is { Count: > 0 })
        {
            var primary = AgentSpeedMonitor.PrimaryIndex(agents);
            if (primary >= 0) { target = agents[primary].ThreadId; title = agents[primary].Name + " TPS"; targetAnchor = childTps; }
        }
        else if (!overChart && _panel is { Visible: true } && _panel.SpeedAt(pointer) is { } hit)
        { target = hit.Agent.ThreadId; title = hit.Agent.Name + " TPS"; targetAnchor = hit.Bounds; fromDetails = true; }
        if (target is not null && target != _chartAgent)
        { _chartState.Reset(); _chart?.Hide(); _chartAgent = target; }
        if (target is not null) { _chartAnchor = targetAnchor; _chartTitle = title; _chartFromDetails = fromDetails; }
        if (!_chartState.Sample(true, target is not null, overChart, Environment.TickCount64))
        { _chart?.Hide(); return; }
        if (_chartAgent is null) return;
        var chartBounds = _chartFromDetails && _panel is { Visible: true }
            ? TpsHistoryPopup.CalculateDetailsBounds(_panel.Bounds, area, factor)
            : TpsHistoryPopup.CalculateBounds(_chartAnchor, area, factor);
        if (chartBounds.IsEmpty) { _chartState.Reset(); _chart?.Hide(); return; }
        _chart ??= new TpsHistoryPopup();
        var now = DateTime.UtcNow;
        if (_chart.Bounds != chartBounds) _chart.Bounds = chartBounds;
        _chart.UpdateContent(_chartTitle, _history.Read(snapshot.ThreadId, _chartAgent, now), palette, factor, now);
        if (!_chart.Visible) { _chart.Show(); _chart.RaiseWithoutActivation(); }
    }
    internal void Reset()
    { _state.Reset(); _chartState.Reset(); _panel?.Hide(); _chart?.Hide(); _chartAgent = null; }
    public void Dispose() { Reset(); _panel?.Dispose(); _chart?.Dispose(); }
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
    private int ShadowInset => (int)Math.Ceiling(8*_factor);
    private int CardWidth => Math.Max(1,ClientSize.Width-2*ShadowInset);
    private int CardHeight => Math.Max(1,ClientSize.Height-2*ShadowInset);
    private bool HasOverflow => _agents.Count > Math.Max(1, (int)((CardHeight - 48 * _factor) / (56 * _factor)));
    internal int VisibleRows => Math.Max(1, (int)((CardHeight - (48 + (HasOverflow ? 32 : 0)) * _factor) / (56 * _factor)));
    internal static Rectangle OuterBounds(Rectangle card,float factor)=>Rectangle.Inflate(card,(int)Math.Ceiling(8*factor),(int)Math.Ceiling(8*factor));
    internal bool IsAlphaLayered => (GetWindowLong(Handle,-20)&0x80000)!=0;
    internal bool HasClassicShadow => (GetClassLong(Handle,-26)&0x20000)!=0;
    internal bool LastSurfaceUploadSucceeded {get;private set;}
    private Color Surface => _palette.Background.GetBrightness() > .5f ? Color.White : Color.FromArgb(35,35,35);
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
        BackColor = Surface;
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
    private static GraphicsPath Rounded(RectangleF bounds, float radius)
    {
        var path=new GraphicsPath();var d=Math.Max(1,Math.Min(radius*2,Math.Min(bounds.Width,bounds.Height)));
        path.AddArc(bounds.Left,bounds.Top,d,d,180,90);path.AddArc(bounds.Right-d,bounds.Top,d,d,270,90);
        path.AddArc(bounds.Right-d,bounds.Bottom-d,d,d,0,90);path.AddArc(bounds.Left,bounds.Bottom-d,d,d,90,90);
        path.CloseFigure();return path;
    }
    private void InvalidateSurface(){_surfaceDirty=true;if(IsHandleCreated&&Visible)RefreshSurface();else Invalidate();}
    private void RefreshSurface()
    {
        if(!_surfaceDirty||!IsHandleCreated||Width<1||Height<1)return;
        using var bitmap=RenderPreview();LastSurfaceUploadSucceeded=AlphaPopupSurface.Upload(this,bitmap);
        if(LastSurfaceUploadSucceeded)_surfaceDirty=false;
    }
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);_surfaceDirty=true;RefreshSurface();}
    protected override void OnShown(EventArgs e){base.OnShown(e);RefreshSurface();}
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
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var width=CardWidth;var height=CardHeight;
        for(var i=7;i>=1;i--)
        {
            var spread=i*_factor;var alpha=(int)Math.Round(8*Math.Exp(-i*i/18d));
            using var shadow=Rounded(new(ShadowInset-spread,ShadowInset+2*_factor-spread,width+2*spread,height+2*spread),12*_factor+spread);
            using var brush=new SolidBrush(Color.FromArgb(alpha,0,0,0));g.FillPath(brush,shadow);
        }
        g.TranslateTransform(ShadowInset,ShadowInset);
        using var surface=Rounded(new(.5f,.5f,Math.Max(1,width-1),Math.Max(1,height-1)),12*_factor);
        using var fill=new SolidBrush(Surface);g.FillPath(fill,surface);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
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
        Text("子代理",normal,_palette.Label,new(pad,2*_factor,60*_factor,36*_factor));
        Text("最近响应速度 ≈",small,_palette.Label,new(width-pad-120*_factor,2*_factor,120*_factor,36*_factor),true);
        using(var badge=Rounded(new(72*_factor,12*_factor,26*_factor,18*_factor),9*_factor))
        {
            using var badgeFill=new SolidBrush(Color.FromArgb(10,_palette.Value));g.FillPath(badgeFill,badge);
            using var centered=(StringFormat)left.Clone();centered.Alignment=StringAlignment.Center;
            using var countBrush=new SolidBrush(_palette.Label);
            g.DrawString(_agents.Count.ToString(),small,countBrush,new RectangleF(72*_factor,12*_factor,26*_factor,18*_factor),centered);
        }
        for (var row = 0; row < VisibleRows && _first + row < _agents.Count; row++)
        {
            var index = _first + row; var agent = _agents[index]; var y = (40 + row * 56) * _factor;
            var rateWidth = Math.Min(122 * _factor, width * .4f);
            var reading = SpeedDisplay.Agent(agent, DateTime.UtcNow);
            DesktopAgentAvatar.Draw(g,agent.ThreadId,new(pad+4*_factor,y+14*_factor,20*_factor,20*_factor),
                _palette.Background.GetBrightness()<=.5f);
            var textX=pad+40*_factor;
            var duplicate=_agents.Count(a=>a.Name==agent.Name)>1;
            Text(agent.Name+(duplicate ? $" #{index+1}" : ""),value,_palette.Value,
                new(textX,y+2*_factor,width-textX-pad-rateWidth-8*_factor,24*_factor));
            Text(SpeedDisplay.Text(reading, agent.Streaming),normal,
                reading.Rate is null || !agent.Streaming ? _palette.Label : _palette.Value,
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
            Text("‹ 上页",small,_palette.Label,new(pad,footerY,width/2-pad,32*_factor));
            Text($"{_first+1}–{Math.Min(_agents.Count,_first+VisibleRows)}/{_agents.Count}  下页 ›",small,_palette.Label,
                new(width/2,footerY,width/2-pad,32*_factor),true);
        }
        g.DrawPath(border,surface);
    }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h,int index);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h,uint command);
    [DllImport("user32.dll",EntryPoint="GetClassLongW")]private static extern uint GetClassLong(IntPtr h,int index);
}
