using System.Drawing;
using System.Windows.Automation;

namespace CodexStatusbar;

internal sealed record TopBarNode(int Parent, string Kind, string Name, string AutomationId, IntRect Bounds);
internal sealed record TopBarFrame(IReadOnlyList<TopBarNode> Nodes, string DocumentTitle, bool Complete, string Failure);
internal sealed record TopBarSelection(IntRect Lane, string Source, string Reason, IntRect HeaderBounds, int HeaderNode = -1);

internal static class HeaderRefreshPolicy
{
    internal const int ReadIntervalMs=100;
    internal const int PresentationIntervalMs=50;
    internal const int MissingHeaderIntervalMs=500;
    internal const int StructureAuditIntervalMs=1000;
    internal static bool StructureAuditDue(long sinceSuccessfulDiscovery)=>sinceSuccessfulDiscovery<0
        ||sinceSuccessfulDiscovery>=StructureAuditIntervalMs;
    internal static int FreshnessBudget(int intervalMs,long readMs)=>
        (int)Math.Clamp(Math.Max(intervalMs,readMs+PresentationIntervalMs)+readMs+150,400,2000);
    internal static bool IsFresh(long ageMs,int budgetMs=400)=>ageMs>=0&&ageMs<=budgetMs;
    // A cache miss can turn a 1-ms read into a full provider walk. Allow that *outstanding*
    // replacement to finish, without granting a stale lane an unbounded lifetime.
    internal static bool CanPresent(long ageMs,int budgetMs,long? pendingMs)=>IsFresh(ageMs,budgetMs)
        || ageMs>=0 && ageMs<=Math.Min(2000,budgetMs+750)
            && pendingMs is >=0 and <=1000;
    internal static int StableVariant(int fitted,int previous,IReadOnlyList<double> widths,int laneWidth,uint dpi,int scale)
    {
        if(fitted<0||previous<0||previous>=widths.Count||fitted>=previous
            || OverlayLayoutCalculator.GetCapsuleSizeForText(widths[previous],dpi,scale).Width>laneWidth)return fitted;
        // Shrink immediately; expand only with spare room, so changing digit widths don't oscillate.
        var margin=ManualAttachmentRules.DipToPixels(16,dpi);
        for(var candidate=fitted;candidate<previous;candidate++)
            if(laneWidth-OverlayLayoutCalculator.GetCapsuleSizeForText(widths[candidate],dpi,scale).Width>=margin)
                return candidate;
        return previous;
    }
    internal static int LoadingWidth(long bindingAgeMs,bool waiting,int previousWidth)=>
        waiting&&bindingAgeMs is >=0 and <=1000?previousWidth:0;
    internal static bool HostEventRequiresHide(HostWindowEventKind kind,IntRect? expected,IntRect? current)=>
        kind is HostWindowEventKind.MinimizeStart or HostWindowEventKind.MovesizeStart
        || kind==HostWindowEventKind.LocationChange&&(expected is null||current is null||expected!=current);
}

/// <summary>Reads the free part of the chat tab row, independently of the composer.</summary>
internal sealed class TopBarDockTracker
{
    private sealed record Snapshot(IntPtr Handle, IntRect Host, uint Dpi, IntRect Lane, long ReadAt, string Source,
        int FreshForMs,int RefreshIntervalMs,long ReadDurationMs);
    private Snapshot? _latest;
    private int _pending;
    private long _pendingSince;
    private int _variant=-1;
    private long _lastRequest = -1000;
    private string _readReason = "waiting for chat header";
    private AutomationElement? _cachedHeader,_cachedRoot;
    private IntPtr _referenceHandle;
    private int _fullReads,_cachedReads;
    private long _lastSuccessfulDiscovery=-10000;
    private int _structureAudits;
    private int _referenceReady;
    private readonly bool _fullDiscoveryOnly;
    private readonly Action? _beforeRead;
    internal TopBarDockTracker(bool fullDiscoveryOnly=false,Action? beforeRead=null)
    { _fullDiscoveryOnly=fullDiscoveryOnly;_beforeRead=beforeRead; }
    internal long? LatestAgeMs=>Volatile.Read(ref _latest) is { } s?Environment.TickCount64-s.ReadAt:null;
    internal int? LatestBudgetMs=>Volatile.Read(ref _latest)?.FreshForMs;
    internal int ResolvedLaneWidth {get;private set;}
    private long? PendingAgeMs=>Volatile.Read(ref _pending)==1?Environment.TickCount64-Volatile.Read(ref _pendingSince):null;
    private bool CanPresent(Snapshot snapshot)=>HeaderRefreshPolicy.CanPresent(Environment.TickCount64-snapshot.ReadAt,snapshot.FreshForMs,PendingAgeMs);
    internal string Diagnostic => Volatile.Read(ref _latest) is not { } snapshot?Volatile.Read(ref _readReason):
        CanPresent(snapshot)?snapshot.Source:
        $"header snapshot expired: {snapshot.Source}; age={Environment.TickCount64-snapshot.ReadAt}ms; budget={snapshot.FreshForMs}ms; pending={PendingAgeMs?.ToString()??"none"}ms; read={snapshot.ReadDurationMs}ms";

    public bool HasReference => Volatile.Read(ref _latest) is { } snapshot
        && CanPresent(snapshot);

    public OverlayLayoutResult? Resolve(CodexWindowInfo host, IReadOnlyList<double> widths,
        int scale, out int variant,int minimumWidth=0)
    {
        // UIA calls stay off the forms thread. Only one read may be outstanding.
        var interval=Volatile.Read(ref _referenceReady)==1?HeaderRefreshPolicy.ReadIntervalMs:HeaderRefreshPolicy.MissingHeaderIntervalMs;
        if (Environment.TickCount64 - _lastRequest >= interval
            && Interlocked.CompareExchange(ref _pending, 1, 0) == 0)
        {
            _lastRequest = Environment.TickCount64;
            Volatile.Write(ref _pendingSince,_lastRequest);
            _ = Task.Run(() =>
            {
                try { Volatile.Write(ref _latest, Read(host)); }
                finally { Interlocked.Exchange(ref _pending, 0); }
            });
        }

        variant = -1;
        var snapshot = Volatile.Read(ref _latest);
        if (snapshot is null || snapshot.Handle != host.Handle || !CanPresent(snapshot)
            || snapshot.Host.Width != host.WindowBounds.Width
            || snapshot.Host.Height != host.WindowBounds.Height || snapshot.Dpi != host.Dpi)
            return null;

        var lane = PositionFastPathRules.Translate(snapshot.Lane,
            host.WindowBounds.X - snapshot.Host.X, host.WindowBounds.Y - snapshot.Host.Y);
        ResolvedLaneWidth=lane.Width;
        var fitting=OverlayLayoutCalculator.SelectFittingCapsuleVariant(widths,lane.Width,host.Dpi,scale);
        var stable=HeaderRefreshPolicy.StableVariant(fitting,_variant,widths,lane.Width,host.Dpi,scale);
        // Re-use the same measured renderer/layout; only the verbosity decision has hysteresis.
        var adjusted=stable<0?widths:widths.Skip(stable).ToArray();
        var layout=CalculateLayout(host,lane,adjusted,scale,out variant,minimumWidth);
        if(variant>=0 && stable>=0)variant+=stable;
        _variant=variant;
        return layout;
    }

    private Snapshot? Read(CodexWindowInfo host)
    {
        var started=Environment.TickCount64;
        _beforeRead?.Invoke(); // Read-only probe can inject provider latency without changing Desktop.
        var audit=HeaderRefreshPolicy.StructureAuditDue(started-_lastSuccessfulDiscovery);
        var frame=_fullDiscoveryOnly||audit?null:ReadCachedHeader(host);
        var selected=frame is null?null:SelectHeader(host,frame);
        if(selected is null || selected.Lane.IsEmpty)
        {
            frame=ReadFrame(host,out var references);_fullReads++;
            selected=SelectHeader(host,frame);
            if(audit)_structureAudits++;
            if(audit&&!frame.Complete&&Volatile.Read(ref _latest) is { } last)
            {
                // A provider exception is not a verified new layout. Retry discovery without
                // renewing the original snapshot lease; repeated failures still expire normally.
                Volatile.Write(ref _readReason,selected.Reason);
                return last;
            }
            if(frame.Complete)_lastSuccessfulDiscovery=Environment.TickCount64;
            _cachedRoot=_cachedHeader=null;_referenceHandle=IntPtr.Zero;
            Volatile.Write(ref _referenceReady,0);
            var cacheRoot=FindCacheRoot(host,frame,selected);
            if(!_fullDiscoveryOnly && cacheRoot>=0 && references.Count==frame.Nodes.Count)
            {
                _cachedRoot=references[0];_cachedHeader=references[cacheRoot];_referenceHandle=host.Handle;
                Volatile.Write(ref _referenceReady,1);
            }
        }
        else _cachedReads++;
        Volatile.Write(ref _readReason, selected.Reason);
        var interval=Volatile.Read(ref _referenceReady)==1?HeaderRefreshPolicy.ReadIntervalMs:HeaderRefreshPolicy.MissingHeaderIntervalMs;
        var duration=Environment.TickCount64-started;
        return selected.Lane.IsEmpty || !HostWindowSampler.TryReadWindowRect(host.Handle, out var current)
            || current != host.WindowBounds ? null : new Snapshot(host.Handle, host.WindowBounds,
                host.Dpi, selected.Lane, started, selected.Source,
                HeaderRefreshPolicy.FreshnessBudget(interval,duration),interval,duration);
    }

    internal static int FindCacheRoot(CodexWindowInfo host,TopBarFrame frame,TopBarSelection selection)
    {
        if(selection.HeaderNode<0 || selection.Lane.IsEmpty)return -1;
        var nodes=frame.Nodes;var scope=selection.HeaderNode;
        // The shared top row can contain both the chat toolbar and a sibling browser-tab row.
        // The semantic toolbar bounds its own lane. The geometric fallback needs the shared band.
        for(int parent=nodes[scope].Kind=="ToolBar"?-1:nodes[scope].Parent,remaining=nodes.Count;
            parent>=0&&parent<nodes.Count&&remaining-->0;parent=nodes[parent].Parent)
        {
            var rect=nodes[parent].Bounds;
            if(rect.Height>=ManualAttachmentRules.DipToPixels(36,host.Dpi)
                &&rect.Height<=ManualAttachmentRules.DipToPixels(80,host.Dpi)
                &&rect.Top<=selection.HeaderBounds.Top && rect.Bottom>=selection.HeaderBounds.Bottom)scope=parent;
        }
        var subset=new List<TopBarNode>();var map=new Dictionary<int,int>();
        for(var i=0;i<nodes.Count;i++)
        {
            if(i!=scope&&!map.ContainsKey(nodes[i].Parent))continue;
            map[i]=subset.Count;subset.Add(nodes[i] with{Parent=i==scope?-1:map[nodes[i].Parent]});
        }
        // Unusual providers may place a relevant obstacle in another branch. Retain full discovery
        // for that structure rather than enabling a fast cache with a wider, unsafe lane.
        return SelectHeader(host,new(subset,frame.DocumentTitle,frame.Complete,frame.Failure)).Lane==selection.Lane?scope:-1;
    }

    // One provider cache request reads the verified chat header subtree. No per-node COM traversal,
    // no browser document/content walk, and all newly appearing header buttons are included.
    private TopBarFrame? ReadCachedHeader(CodexWindowInfo host)
    {
        if(_cachedHeader is null || _cachedRoot is null || _referenceHandle!=host.Handle)return null;
        try
        {
            var request=new CacheRequest{TreeScope=TreeScope.Subtree,TreeFilter=Automation.RawViewCondition};
            foreach(var property in new[]{AutomationElement.BoundingRectangleProperty,AutomationElement.IsOffscreenProperty,
                AutomationElement.ControlTypeProperty,AutomationElement.AutomationIdProperty,AutomationElement.NameProperty})request.Add(property);
            var root=_cachedHeader.GetUpdatedCache(request);
            var nodes=new List<TopBarNode>();
            var pending=new Stack<(AutomationElement Element,int Parent)>();pending.Push((root,-1));
            var bandBottom=host.WindowBounds.Top+ManualAttachmentRules.DipToPixels(120,host.Dpi);
            var visited=0;
            while(pending.Count>0 && ++visited<=900)
            {
                var (element,parent)=pending.Pop();var cached=element.Cached;
                if(cached.IsOffscreen || cached.ControlType==ControlType.Document || cached.AutomationId=="app-shell-sidebar")continue;
                var bounds=cached.BoundingRectangle;
                if(bounds.IsEmpty || bounds.Top>=bandBottom || bounds.Bottom<=host.WindowBounds.Top)continue;
                var rect=new IntRect((int)bounds.X,(int)bounds.Y,(int)bounds.Width,(int)bounds.Height);
                if(rect.IsEmpty)continue;
                var index=nodes.Count;
                nodes.Add(new(parent,cached.ControlType.ProgrammaticName.Replace("ControlType.",""),cached.Name,cached.AutomationId,rect));
                foreach(AutomationElement child in element.CachedChildren)pending.Push((child,index));
            }
            return new(nodes,_cachedRoot.Current.Name,pending.Count==0,pending.Count>0?"cached header traversal limit":"");
        }
        catch(Exception error) when(error is ElementNotAvailableException or System.Runtime.InteropServices.COMException
            or InvalidOperationException or UnauthorizedAccessException or ArgumentException){return null;}
    }

    internal object MeasureReads(CodexWindowInfo host,int count,int intervalMs=0)
    {
        var measurements=new List<object>();
        for(var i=0;i<count;i++)
        {
            var full=_fullReads;var cached=_cachedReads;var start=System.Diagnostics.Stopwatch.GetTimestamp();
            var snapshot=Read(host);
            measurements.Add(new{Index=i,ElapsedMs=System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                FullWalk=_fullReads>full,CachedHeader=_cachedReads>cached,Lane=snapshot?.Lane,
                snapshot?.FreshForMs,snapshot?.RefreshIntervalMs,snapshot?.ReadDurationMs,
                Fresh=snapshot is not null&&HeaderRefreshPolicy.IsFresh(Environment.TickCount64-snapshot.ReadAt,snapshot.FreshForMs)});
            if(intervalMs>0&&i+1<count)Thread.Sleep(intervalMs);
        }
        return new{FullReads=_fullReads,CachedReads=_cachedReads,Measurements=measurements,
            StructureAudits=_structureAudits,StructureAuditIntervalMs=HeaderRefreshPolicy.StructureAuditIntervalMs,
            PeriodicAuditObserved=_structureAudits>=2&&_cachedReads>0,
            ReadIntervalMs=HeaderRefreshPolicy.ReadIntervalMs,PresentationIntervalMs=HeaderRefreshPolicy.PresentationIntervalMs};
    }

    internal static TopBarFrame ReadFrame(CodexWindowInfo host)=>ReadFrame(host,out _);
    private static TopBarFrame ReadFrame(CodexWindowInfo host,out IReadOnlyList<AutomationElement> references)
    {
        references=[];
        try
        {
            var window = AutomationElement.FromHandle(host.Handle);
            var root = window.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "RootWebArea")));
            if (root is null) return new([], "", false, "app document unavailable");
            var title = root.Current.Name;
            var walker = TreeWalker.RawViewWalker;
            var nodes = new List<TopBarNode>();
            var elements=new List<AutomationElement>();
            var pending = new Stack<(AutomationElement Element, int Depth, int Parent)>();
            pending.Push((root, 0, -1));
            var visited = 0;
            var bandBottom = host.WindowBounds.Top + ManualAttachmentRules.DipToPixels(120, host.Dpi);
            while (pending.Count > 0 && ++visited <= 900)
            {
                var (element, depth, parent) = pending.Pop();
                var current = element.Current;
                if (current.IsOffscreen) continue;
                // The embedded browser has its own document and may imitate any app control name.
                if (depth > 0 && current.ControlType == ControlType.Document) continue;
                if (current.AutomationId == "app-shell-sidebar") continue;
                var bounds = current.BoundingRectangle;
                if (bounds.IsEmpty) continue;
                var rect = new IntRect((int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height);
                if (rect.IsEmpty || rect.Top >= bandBottom || rect.Bottom <= host.WindowBounds.Top) continue;
                var index = nodes.Count;
                nodes.Add(new(parent, current.ControlType.ProgrammaticName.Replace("ControlType.", ""),
                    current.Name, current.AutomationId, rect));
                elements.Add(element);
                if (depth >= 24) continue;
                var child = walker.GetFirstChild(element);
                while (child is not null && pending.Count < 900)
                {
                    pending.Push((child, depth + 1, index));
                    child = walker.GetNextSibling(child);
                }
            }
            references=elements;
            return new(nodes, title, pending.Count == 0, pending.Count > 0 ? "header traversal limit" : "");
        }
        catch (Exception exception) when (exception is ElementNotAvailableException
            or System.Runtime.InteropServices.COMException or InvalidOperationException
            or UnauthorizedAccessException or ArgumentException)
        {
            return new([], "", false, "header UIA: " + exception.GetType().Name);
        }
    }

    internal static TopBarSelection SelectHeader(CodexWindowInfo host, TopBarFrame frame)
    {
        TopBarSelection Missing(string reason) => new(default, "none", reason, default);
        if (!frame.Complete) return Missing(frame.Failure);
        var nodes = frame.Nodes;
        bool IsDescendant(int node, int ancestor)
        {
            var remaining = nodes.Count + 1;
            while (node >= 0 && node < nodes.Count && remaining-- > 0)
            {
                if (node == ancestor) return true;
                node = nodes[node].Parent;
            }
            return false;
        }
        bool Inside(IntRect outer, IntRect inner) => inner.Left >= outer.Left && inner.Right <= outer.Right
            && inner.Top >= outer.Top && inner.Bottom <= outer.Bottom;
        int HeaderAncestor(int node)
        {
            var bounds = nodes[node].Bounds;
            var remaining = nodes.Count + 1;
            var selected = -1;
            var selectedWidth = 0;
            for (var parent = nodes[node].Parent; parent >= 0 && parent < nodes.Count && remaining-- > 0;
                parent = nodes[parent].Parent)
            {
                var row = nodes[parent].Bounds;
                if (row.Height >= ManualAttachmentRules.DipToPixels(36, host.Dpi)
                    && row.Height <= ManualAttachmentRules.DipToPixels(80, host.Dpi)
                    && row.Top < host.WindowBounds.Top + ManualAttachmentRules.DipToPixels(80, host.Dpi)
                    && row.Width > bounds.Width && Inside(row, bounds))
                {
                    if (nodes[parent].Kind == "ToolBar") return parent;
                    if (row.Width <= selectedWidth) continue;
                    selected = parent;
                    selectedWidth = row.Width;
                }
            }
            return selected;
        }
        bool InsideContentTab(int node)
        {
            var remaining = nodes.Count + 1;
            for (var parent = nodes[node].Parent; parent >= 0 && parent < nodes.Count && remaining-- > 0;
                parent = nodes[parent].Parent)
                if (nodes[parent].Kind == "TabItem") return true;
            return false;
        }
        var indices = Enumerable.Range(0, nodes.Count).ToArray();
        var chat = indices.Where(i => nodes[i].AutomationId.EndsWith("-chat-tab", StringComparison.Ordinal)
                && HeaderAncestor(i) >= 0).OrderBy(i => nodes[i].Bounds.Left).FirstOrDefault(-1);
        if (chat < 0 && !string.IsNullOrWhiteSpace(frame.DocumentTitle))
            chat = indices.Where(i => nodes[i].Kind is "Text" or "Button" or "Header"
                    && nodes[i].Name == frame.DocumentTitle && !InsideContentTab(i))
                .Select(i => (Index: i, Row: HeaderAncestor(i)))
                .Where(candidate => candidate.Row >= 0)
                .OrderByDescending(candidate => nodes[candidate.Row].Kind == "ToolBar")
                .ThenBy(candidate => nodes[candidate.Index].Bounds.Top)
                .ThenBy(candidate => nodes[candidate.Index].Bounds.Left)
                .Select(candidate => candidate.Index).FirstOrDefault(-1);
        if (chat < 0) return Missing("no verified chat tab or title header; browser new-tab ignored");
        var header = HeaderAncestor(chat);
        var anchor = nodes[chat].Bounds;
        var rowBounds = nodes[header].Bounds;
        bool SameRow(IntRect rect) => rect.Top < anchor.Bottom && rect.Bottom > anchor.Top;
        var hasTab = nodes[chat].AutomationId.EndsWith("-chat-tab", StringComparison.Ordinal);
        var plus = hasTab ? indices.Where(i => nodes[i].Kind == "Button"
                && nodes[i].Name is "新标签页" or "新建标签页" or "New tab" or "New Tab"
                && IsDescendant(i, header) && SameRow(nodes[i].Bounds)
                && nodes[i].Bounds.Left >= anchor.Right)
            .OrderBy(i => nodes[i].Bounds.Left).FirstOrDefault(-1) : -1;
        var source = plus >= 0 ? "chat tab row" : "chat title row";
        if (plus >= 0) anchor = nodes[plus].Bounds;
        // UIA can report unclipped text or buttons from the scrolling transcript at the
        // same Y as the top bar. Only controls in this toolbar can consume its free space.
        var hasToolbar = nodes[header].Kind == "ToolBar";
        var controls = indices.Where(i => nodes[i].Kind is "Button" or "TabItem" or "MenuItem"
                or "Hyperlink" or "Text" or "Edit")
            .Where(i => !hasToolbar || IsDescendant(i, header))
            .Select(i => nodes[i].Bounds).ToList();
        if (plus < 0)
        {
            // Inline chat actions belong to the title cluster; right-aligned actions bound the lane.
            var gap = ManualAttachmentRules.DipToPixels(8, host.Dpi);
            foreach (var rect in controls.OrderBy(rect => rect.Left))
                if (SameRow(rect) && rect.Left >= anchor.Left && rect.Left <= anchor.Right + gap
                    && rect.Right > anchor.Right && rect.Width <= ManualAttachmentRules.DipToPixels(40, host.Dpi))
                    anchor = anchor with { Width = rect.Right - anchor.Left };
        }
        // A pane boundary is a hard obstacle even when its last toolbar button is absent.
        controls.Add(new IntRect(rowBounds.Right, rowBounds.Top, 1, rowBounds.Height));
        var lane = CalculateLane(host, anchor, controls);
        return new(lane, source, lane.IsEmpty ? source + ": no safe space" : source,
            rowBounds,header);
    }

    internal static IntRect CalculateLane(CodexWindowInfo host, IntRect newTab, IReadOnlyList<IntRect> controls)
    {
        var visible = OverlayLayoutCalculator.ResolveVisibleHost(host);
        var gap = ManualAttachmentRules.DipToPixels(8, host.Dpi);
        var center = newTab.Top + newTab.Height / 2;
        var height = ManualAttachmentRules.DipToPixels(24, host.Dpi);
        var top = center - height / 2;
        var bottom = top + height;
        var left = Math.Max(visible.Left, newTab.Right + gap);
        var right = visible.Right - gap;
        foreach (var rect in controls)
            if (rect.Left >= newTab.Right && rect.Top < bottom && rect.Bottom > top)
                right = Math.Min(right, rect.Left - gap);
        return visible.IsEmpty || top < visible.Top || bottom > visible.Bottom || right <= left
            ? default : new IntRect(left, top, right - left, height);
    }

    internal static OverlayLayoutResult? CalculateLayout(CodexWindowInfo host, IntRect lane,
        IReadOnlyList<double> widths, int scale, out int variant,int minimumWidth=0)
    {
        var visible = OverlayLayoutCalculator.ResolveVisibleHost(host);
        var left = Math.Max(lane.Left, visible.Left);
        var right = Math.Min(lane.Right, visible.Right);
        if (lane.IsEmpty || visible.IsEmpty || lane.Top < visible.Top || lane.Bottom > visible.Bottom)
        {
            variant = -1;
            return null;
        }
        lane = lane with { X = left, Width = Math.Max(0, right - left) };
        variant = OverlayLayoutCalculator.SelectFittingCapsuleVariant(widths, lane.Width, host.Dpi, scale);
        if (variant < 0 || lane.IsEmpty) return null;
        var size = OverlayLayoutCalculator.GetCapsuleSizeForText(widths[variant], host.Dpi, scale);
        if (size.Height > lane.Height) return null;
        // A narrow lane keeps its available width. A wide header adds at most 48 DIP of
        // breathing room instead of spreading the metrics over the entire maximized window.
        var extra = (int)Math.Ceiling(48 * host.Dpi / 96d
            * ManualAttachmentRules.SanitizeScale(scale) / 100d);
        size = new Size(Math.Min(lane.Width, Math.Max(size.Width + extra,minimumWidth)), size.Height);
        return OverlayLayoutCalculator.Calculate(new OverlayLayoutRequest(
            host, AnchorMode.TitleBarTopRight, false, 0, false,
            ManualCapsuleTopLeft: new Point(lane.Left, lane.Top + (lane.Height - size.Height) / 2),
            ScalePercent: scale, CapsuleSize: size));
    }
}
