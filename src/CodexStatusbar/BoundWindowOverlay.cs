using System.Drawing;

namespace CodexStatusbar;

/// <summary>A deliberately isolated strip bound to one explicitly selected Codex top-level window.</summary>
internal sealed class BoundWindowOverlay : IDisposable
{
    private readonly IntPtr _hostHandle;
    private string _threadId;
    private readonly string _sessionRoot;
    private readonly OverlaySettings _settings;
    private readonly DebugDiagnostics _debug;
    private readonly AgentSpeedMonitor _agentSpeeds;
    private TokenLogMonitor? _monitor;
    private TokenLogMonitor? _pollingMonitor;
    private Func<TokenSnapshot?>? _cloudSnapshot;
    private long _sessionGeneration;
    private readonly TokenStripForm _form;
    private readonly AgentHoverController _agentHover;
    private readonly ComposerDockTracker _dockTracker;
    private readonly TopBarDockTracker _topBarTracker = new();
    private readonly HostWindowSampler _hostSampler = new();
    private readonly SynchronizationContext? _uiContext;
    private TokenSnapshot? _snapshot;
    private TokenSnapshot? _presentedSnapshot;
    private DisplayField _presentedPrimary;
    private DisplayField _presentedSecondary;
    private DisplayField _presentedFields;
    private bool _presentationInitialized;
    private DateTime _nextSpeedExpiryUtc = DateTime.MaxValue;
    private ComposerDockSnapshot? _lastDock;
    private long _lastDockRevision = -1;
    private OverlayLayoutResult? _lastLayout;
    private int _pollInFlight;
    private int _disposed;
    private bool _awaitingShapeResync;
    private long _resyncWalkCount;
    private int _responsiveLevel = -1;
    private string? _lastPlacementReport;
    private readonly System.Windows.Forms.Timer _headerTimer;
    private Rectangle _composerHoverArea;
    private CodexWindowTarget? _headerTarget;
    private OverlayThemePalette? _headerPalette;
    private long _lastHeaderOcclusionCheck;
    private IntRect _headerOcclusionBounds;
    private bool _headerOcclusionPass;
    private long _bindingChangedAt=-10000;
    private bool _surfaceSuppressed;
    internal void SetSurfaceSuppressed(bool suppressed)
    {
        _surfaceSuppressed=suppressed;
        if(suppressed){_headerTimer.Stop();_headerTarget=null;Hide("dot messaging: no verified metrics interface");}
    }

    public bool Visible => _form.Visible;
    internal string ThreadId => _threadId;
    internal WindowPlacementStatus Placement => new(_hostHandle.ToInt64(), Visible,
        HasReadyPlacement, _threadId != CloudMetricsMonitor.UnboundThreadId,
        _lastPlacementReport ?? "initializing", _form.CurrentTpsText);
    public bool HasReadyPlacement => _settings.PositionMode == OverlayPositionMode.TopBar
        ? _topBarTracker.HasReference
        : _dockTracker.Latest.HasReference && ComposerDockTracker.IsCoherentUiaSnapshot(_dockTracker.Latest);

    public BoundWindowOverlay(
        CodexWindowTarget target,
        string threadId,
        string sessionRoot,
        OverlaySettings settings,
        DebugDiagnostics debug,
        Func<TokenSnapshot?>? cloudSnapshot = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionRoot);
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _debug = debug ?? throw new ArgumentNullException(nameof(debug));
        _agentSpeeds = new AgentSpeedMonitor(sessionRoot);
        _hostHandle = target.HostWindow.Handle;
        _threadId = threadId;
        _sessionRoot = sessionRoot;
        _uiContext = SynchronizationContext.Current;

        _cloudSnapshot = cloudSnapshot;
        _monitor = cloudSnapshot is null ? new TokenLogMonitor(sessionRoot)
        {
            PinActiveSession = true,
            IsForcedPin = true,
            PreferredThreadId = threadId
        } : null;
        _form = new TokenStripForm();
        _agentHover = new AgentHoverController(_form);
        _form.SetTransparentBackground(settings.TransparentBackground);
        _form.SetTextShadow(settings.TextShadow);
        _dockTracker = new ComposerDockTracker(() => _hostHandle)
        {
            Enabled = settings.PositionMode == OverlayPositionMode.ComposerContextLeft,
            WalkOnReferenceMove = true,
            AccurateRefreshIntervalMs = 350
        };
        _dockTracker.Start();
        _hostSampler.Bind(_hostHandle, OnHostEvent);
        _headerTimer=new System.Windows.Forms.Timer{Interval=HeaderRefreshPolicy.PresentationIntervalMs};
        _headerTimer.Tick+=(_,_)=>RefreshHeaderFrame();
        _form.Hide();
        RequestPoll();
    }

    // Keep the HWND, UIA calibration and surface alive while only the conversation changes.
    public void SwitchThread(string threadId, Func<TokenSnapshot?>? cloudSnapshot)
    {
        if (_threadId == threadId) return;
        _agentHover.Reset();
        _sessionGeneration++;
        _bindingChangedAt=Environment.TickCount64;
        _threadId = threadId;
        _cloudSnapshot = cloudSnapshot;
        // The previous poll owns its monitor until its continuation completes.
        var previous = _monitor;
        _monitor = cloudSnapshot is null ? new TokenLogMonitor(_sessionRoot)
        {
            PinActiveSession = true, IsForcedPin = true, PreferredThreadId = threadId
        } : null;
        if (!ReferenceEquals(previous, _pollingMonitor)) previous?.Dispose();
        _snapshot = cloudSnapshot?.Invoke();
        _presentationInitialized = false;
        // The coordinator calls Tick immediately afterwards; commit the new presentation together
        // with that tick's fitted geometry instead of briefly uploading it in the previous bounds.
        RequestPoll();
    }

    public void Tick(CodexWindowTarget target, bool hidden, bool anyCodexForeground, OverlayThemePalette palette)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(palette);
        using var surfaceFrame=_form.DeferSurfaceUpdates();
        _dockTracker.Enabled = _settings.PositionMode == OverlayPositionMode.ComposerContextLeft;
        if (target.HostWindow.Handle != _hostHandle || hidden || _surfaceSuppressed)
        {
            _headerTimer.Stop();_headerTarget=null;
            Hide(_surfaceSuppressed?"dot messaging: no verified metrics interface":"hidden or occluded");
            return;
        }

        RequestPoll();
        _form.ApplyTheme(palette);
        _form.SetTransparentBackground(_settings.TransparentBackground);
        _form.SetTextShadow(_settings.TextShadow);
        RefreshPresentationIfChanged();

        var host = target.HostWindow;
        if (OverlayLayoutCalculator.IsUnusableRect(host.WindowBounds)
            || OverlayLayoutCalculator.IsUnusableRect(host.ExtendedFrameBounds))
        {
            Hide();
            return;
        }

        if (_settings.PositionMode == OverlayPositionMode.TopBar)
        {
            _headerTarget=target;_headerPalette=palette;
            if(GetForegroundWindow()==_hostHandle)_headerTimer.Start();else _headerTimer.Stop();
            PlaceHeader(target,palette,anyCodexForeground);
            return;
        }
        _headerTarget = null;

        var dockRevision = _dockTracker.Revision;
        var dock = dockRevision == _lastDockRevision && _lastDock is not null
            ? _lastDock
            : _dockTracker.Latest;
        if (_awaitingShapeResync)
        {
            if (_dockTracker.WalkCount <= _resyncWalkCount) { Hide("awaiting UIA resync"); return; }
            _awaitingShapeResync = false;
        }
        if (dock.WindowHandle != _hostHandle.ToInt64()
            || !dock.HasReference
            || !ComposerDockTracker.IsCoherentUiaSnapshot(dock))
        {
            Hide($"missing or incoherent composer: source={dock.Source}, failure={dock.Failure}, reference={dock.ReferenceRect}, composer={dock.ComposerRect}, row={dock.RowRect}, left={dock.LeftClusterRect}");
            return;
        }

        var visibleHost = OverlayLayoutCalculator.ResolveVisibleHost(host);
        if (visibleHost.IsEmpty) { Hide(); return; }
        var dpi = host.Dpi == 0 ? 96u : host.Dpi;
        var scale = ManualAttachmentRules.SanitizeScale(_settings.OverlayScalePercent);
        var widths = _form.MeasureCapsuleWidthsDip(_form.CurrentLayout?.Dpi == dpi ? null : dpi);
        var referenceLeft = OverlayLayoutCalculator.ResolveReferenceLeft(dock, visibleHost, dpi);
        var leftLimit = OverlayLayoutCalculator.ResolveStripLeftLimit(dock, visibleHost, dpi);
        var gap = ManualAttachmentRules.DipToPixels(
            OverlaySettings.SanitizeContextGap(_settings.ContextGapDip), dpi);
        var budget = Math.Max(0, referenceLeft - gap - leftLimit);
        var chosen = OverlayLayoutCalculator.SelectFittingCapsuleVariant(widths, budget, dpi, scale);
        chosen = OverlayLayoutCalculator.PreventTransientWidening(
            chosen, _responsiveLevel, widths.Length, _lastDock is not null && _lastDock.ReferenceRect != dock.ReferenceRect);
        // Track the observed reference even when no variant fits. Otherwise a transient
        // zero-width layout leaves the old reference pinned forever, so recovery keeps
        // looking like motion and widening out of the hidden state is never allowed.
        _lastDock = dock;
        _lastDockRevision = dockRevision;
        _responsiveLevel = chosen < 0 ? widths.Length : chosen;
        if (chosen < 0) { Hide($"composer space: budget={budget}, dpi={dpi}"); return; }
        _form.SetCapsuleVariant(chosen);
        var size = OverlayLayoutCalculator.GetCapsuleSizeForText(widths[chosen], dpi, scale);
        var layout = OverlayLayoutCalculator.Calculate(new OverlayLayoutRequest(
            host, AnchorMode.TitleBarTopRight, false, 0, false,
            ScalePercent: scale, CapsuleSize: size, Dock: dock,
            ContextGapDip: _settings.ContextGapDip));
        if (layout.State == OverlayVisualState.HiddenForSpace || !IsOnThisHost(target, layout))
        {
            Hide($"layout={layout.State}, host hit-test={IsOnThisHost(target, layout)}");
            return;
        }

        _lastLayout = layout;
        if (_form.CurrentLayout != layout)
            _form.ApplyLayout(layout);
        if (!_form.Visible)
        {
            _form.Show();
            _form.RefreshSurface();
        }
        _form.SyncHostZOrder(_hostHandle, anyCodexForeground);
        _composerHoverArea = visibleHost.ToRectangle();
        _headerPalette = palette;
        if (GetForegroundWindow() == _hostHandle) _headerTimer.Start();
        else _headerTimer.Stop();
        _agentHover.Tick(_hostHandle, _snapshot, palette, _composerHoverArea, dpi, scale);
        ReportPlacement($"visible: screen={host.WorkingArea}, dpi={dpi}, bounds={layout.WindowBounds}");
    }

    private void RefreshHeaderFrame()
    {
        using var surfaceFrame=_form.DeferSurfaceUpdates();
        if(Volatile.Read(ref _disposed)!=0 || _surfaceSuppressed
            || _headerPalette is null || GetForegroundWindow()!=_hostHandle)
        { _agentHover.Reset(); _headerTimer.Stop();return; }
        if (_settings.PositionMode == OverlayPositionMode.ComposerContextLeft && _form.Visible && _lastLayout is { } composer)
        {
            _agentHover.Tick(_hostHandle, _snapshot, _headerPalette, _composerHoverArea, composer.Dpi, composer.ScalePercent);
            return;
        }
        if (_settings.PositionMode != OverlayPositionMode.TopBar || _headerTarget is null)
        { _agentHover.Reset(); _headerTimer.Stop(); return; }
        // Native host moves/sizing still use the existing host tracker. This path is for internal
        // pane changes whose top-level HWND rectangle never changes.
        if(!HostWindowSampler.TryReadWindowRect(_hostHandle,out var bounds)
            || bounds!=_headerTarget.HostWindow.WindowBounds){Hide("waiting for live host geometry");return;}
        RefreshPresentationIfChanged();
        PlaceHeader(_headerTarget,_headerPalette,true,regularTick:false);
    }

    private void PlaceHeader(CodexWindowTarget target,OverlayThemePalette palette,bool anyCodexForeground,bool regularTick=true)
    {
        var host=target.HostWindow;
        // Keep the placeholder in the last safe width during the first poll, never the last
        // conversation's values. Resolve still clips this reservation to the newly verified lane.
        var loadingWidth=HeaderRefreshPolicy.LoadingWidth(Environment.TickCount64-_bindingChangedAt,
            _snapshot is null || _snapshot.Source=="unbound",_lastLayout?.WindowBounds.Width??0);
        var topLayout=_topBarTracker.Resolve(host,
            _form.MeasureCapsuleWidthsDip(_form.CurrentLayout?.Dpi==host.Dpi?null:host.Dpi),
            _settings.OverlayScalePercent,out var variant,loadingWidth);
        if(topLayout is null){Hide("top bar unavailable: "+_topBarTracker.Diagnostic);return;}
        var now=Environment.TickCount64;
        // Keep the full desktop occlusion walk at its existing cadence. Changed geometry is always
        // checked immediately; unchanged fast frames reuse that result instead of enumerating every HWND.
        if(regularTick || topLayout.WindowBounds!=_headerOcclusionBounds || now-_lastHeaderOcclusionCheck>=350)
        {
            _headerOcclusionPass=IsOnThisHost(target,topLayout);
            _headerOcclusionBounds=topLayout.WindowBounds;_lastHeaderOcclusionCheck=now;
        }
        if(!_headerOcclusionPass){Hide("top bar covered by another window");return;}
        _form.SetCapsuleVariant(variant);_lastLayout=topLayout;
        if(_form.CurrentLayout!=topLayout)_form.ApplyLayout(topLayout);
        if(!_form.Visible){_form.Show();_form.RefreshSurface();}
        _form.SyncHostZOrder(_hostHandle,anyCodexForeground);
        _agentHover.Tick(_hostHandle,_snapshot,palette,
            OverlayLayoutCalculator.ResolveVisibleHost(host).ToRectangle(),host.Dpi,_settings.OverlayScalePercent);
        ReportPlacement($"visible top bar ({_topBarTracker.Diagnostic}): screen={host.WorkingArea}, dpi={host.Dpi}, bounds={topLayout.WindowBounds}; laneWidth={_topBarTracker.ResolvedLaneWidth}; variant={variant}");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();

    public void Hide(string reason = "hidden or occluded")
    {
        _agentHover.Reset();
        if (_settings.PositionMode != OverlayPositionMode.TopBar) _headerTimer.Stop();
        if (Volatile.Read(ref _disposed) == 0 && !_form.IsDisposed)
            _form.Hide();
        ReportPlacement(reason);
    }

    private void ReportPlacement(string report)
    {
        if (report == _lastPlacementReport) return;
        _lastPlacementReport = report;
        RuntimeDiagnostics.Event($"window placement: HWND {_hostHandle.ToInt64():X}, {report}");
        _debug.Event($"window placement: HWND {_hostHandle.ToInt64():X}, thread {_threadId}, {report}");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _headerTimer.Stop();_headerTimer.Dispose();
        _dockTracker.Dispose();
        _hostSampler.Dispose();
        _monitor?.Dispose();
        _agentHover.Dispose();
        if (!_form.IsDisposed) _form.Dispose();
    }

    private void RequestPoll()
    {
        if (Volatile.Read(ref _disposed) != 0
            || Interlocked.CompareExchange(ref _pollInFlight, 1, 0) != 0) return;
        var monitor = _monitor;
        var cloudSnapshot = _cloudSnapshot;
        _pollingMonitor = monitor;
        var generation = _sessionGeneration;
        _ = Task.Run(() =>
        {
            var snapshot = cloudSnapshot is null ? monitor?.Poll() : cloudSnapshot();
            return snapshot is null ? null : _agentSpeeds.Apply(snapshot);
        }).ContinueWith(task =>
        {
            try
            {
                if (Volatile.Read(ref _disposed) == 0
                    && generation == _sessionGeneration
                    && task.Status == TaskStatus.RanToCompletion
                    && task.Result is { } snapshot
                    && string.Equals(snapshot.ThreadId, _threadId, StringComparison.Ordinal))
                {
                    if (!ReferenceEquals(_snapshot, snapshot))
                    {
                        _snapshot = snapshot;
                        _agentHover.Observe(snapshot);
                        _debug.Event($"window data: HWND {_hostHandle.ToInt64():X}, thread {_threadId}");
                        _debug.Write(snapshot);
                    }
                }
            }
            finally
            {
                if (monitor is not null && !ReferenceEquals(monitor, _monitor)) monitor.Dispose();
                _pollingMonitor = null;
                Interlocked.Exchange(ref _pollInFlight, 0);
            }
        }, CancellationToken.None, TaskContinuationOptions.None,
            _uiContext is null ? TaskScheduler.Default : TaskScheduler.FromCurrentSynchronizationContext());
    }

    private bool IsOnThisHost(CodexWindowTarget target, OverlayLayoutResult layout)
    {
        var capsule = CapsuleScreenBounds(layout);
        var y = capsule.Top + capsule.Height / 2;
        var points = new[]
        {
            new Point(capsule.Left, y),
            new Point(capsule.Left + capsule.Width / 2, y),
            new Point(capsule.Right - 1, y)
        };
        var ignored = new HashSet<long>();
        return points.All(point => CodexWindowLocator.IsPointOnKnownHost(target, point, ignored));
    }

    internal static IntRect CapsuleScreenBounds(OverlayLayoutResult layout) => new(
        layout.WindowBounds.X + layout.CapsuleBounds.X,
        layout.WindowBounds.Y + layout.CapsuleBounds.Y,
        layout.CapsuleBounds.Width,
        layout.CapsuleBounds.Height);

    private void RefreshPresentationIfChanged()
    {
        var snapshot = _snapshot is { } current
            && string.Equals(current.ThreadId, _threadId, StringComparison.Ordinal)
                ? current
                : null;
        var primary = _settings.CollapsedPrimaryField;
        var secondary = _settings.CollapsedSecondaryField;
        var fields = _settings.VisibleFields;
        if (_presentationInitialized
            && ReferenceEquals(snapshot, _presentedSnapshot)
            && DateTime.UtcNow < _nextSpeedExpiryUtc
            && primary == _presentedPrimary
            && secondary == _presentedSecondary
            && fields == _presentedFields)
        {
            return;
        }

        var presentation = snapshot is null
            ? OverlayPresentationBuilder.CreateWaiting(
                "正在读取绑定会话…", primary, secondary, fields)
            : OverlayPresentationBuilder.Create(snapshot, primary, secondary, fields);
        _form.SetPresentation(presentation);
        _nextSpeedExpiryUtc = snapshot is null ? DateTime.MaxValue : SpeedDisplay.NextExpiry(snapshot, DateTime.UtcNow);
        _presentedSnapshot = snapshot;
        _presentedPrimary = primary;
        _presentedSecondary = secondary;
        _presentedFields = fields;
        _presentationInitialized = true;
    }

    private void OnHostEvent(HostWindowEventKind kind)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (_settings.PositionMode == OverlayPositionMode.TopBar)
        {
            // Header placement is rebuilt from live host geometry on the next tick. A composer
            // resync must never gate header recovery after moving, resizing or restoring.
            IntRect? actual=HostWindowSampler.TryReadWindowRect(_hostHandle,out var bounds)?bounds:null;
            if(HeaderRefreshPolicy.HostEventRequiresHide(kind,_headerTarget?.HostWindow.WindowBounds,actual))
                Hide("host geometry changing");
            return;
        }
        if (kind is HostWindowEventKind.MovesizeStart or HostWindowEventKind.MinimizeStart)
        {
            Hide();
            _awaitingShapeResync = true;
            _resyncWalkCount = _dockTracker.WalkCount;
            _dockTracker.RequestResync();
            return;
        }
        if (kind is HostWindowEventKind.MovesizeEnd or HostWindowEventKind.MinimizeEnd)
        {
            _awaitingShapeResync = true;
            _resyncWalkCount = _dockTracker.WalkCount;
            _dockTracker.RequestResync();
            return;
        }
        if (kind != HostWindowEventKind.LocationChange
            || _awaitingShapeResync
            || !_hostSampler.TrySample(out var sample)) return;
        if (sample.RequiresRelayout || !sample.Usable)
        {
            Hide();
            _awaitingShapeResync = true;
            _resyncWalkCount = _dockTracker.WalkCount;
            _dockTracker.RequestResync();
            _hostSampler.Commit();
            return;
        }
        var dx = sample.CurrentBounds.X - sample.PreviousBounds.X;
        var dy = sample.CurrentBounds.Y - sample.PreviousBounds.Y;
        if (dx == 0 && dy == 0) { _hostSampler.Commit(); return; }
        _agentHover.Reset();
        if (_lastLayout is not { } oldLayout || _lastDock is not { } oldDock)
        {
            Hide();
            _hostSampler.Commit();
            return;
        }
        var shiftedLayout = oldLayout with
        {
            WindowBounds = PositionFastPathRules.Translate(oldLayout.WindowBounds, dx, dy),
        };
        _lastLayout = shiftedLayout;
        _composerHoverArea.Offset(dx, dy);
        _lastDock = oldDock with
        {
            ReferenceRect = PositionFastPathRules.Translate(oldDock.ReferenceRect, dx, dy),
            RowRect = PositionFastPathRules.Translate(oldDock.RowRect, dx, dy),
            ComposerRect = PositionFastPathRules.Translate(oldDock.ComposerRect, dx, dy),
            LeftClusterRect = PositionFastPathRules.Translate(oldDock.LeftClusterRect, dx, dy)
        };
        if (_form.ApplyLayoutPositionOnly(shiftedLayout)) _hostSampler.Commit();
        else
        {
            Hide();
            _awaitingShapeResync = true;
            _resyncWalkCount = _dockTracker.WalkCount;
            _dockTracker.RequestResync();
            _hostSampler.Commit();
        }
    }
}
