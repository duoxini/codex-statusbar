namespace CodexStatusbar;

internal static class TopBarHeaderTests
{
    internal static IReadOnlyList<(string Name, bool Passed)> Evaluate()
    {
        var results = new List<(string, bool)>();
        void Check(string name, bool passed) => results.Add((name, passed));
        Check("a multi-second cached lane cannot survive a pane change",!HeaderRefreshPolicy.IsFresh(500)
            && !HeaderRefreshPolicy.IsFresh(2999));
        Check("clock reversal never validates a cached header",!HeaderRefreshPolicy.IsFresh(-1));
        // Recorded 1.0.14 transition: a 400-ms cached lease expired just before rediscovery returned.
        Check("in-flight rediscovery covers the captured 63ms expiry gap",HeaderRefreshPolicy.CanPresent(463,400,363));
        Check("completed or absent refresh never receives pending-read grace",!HeaderRefreshPolicy.CanPresent(463,400,null));
        Check("pending rediscovery covers a temporary provider latency spike",HeaderRefreshPolicy.CanPresent(850,400,750));
        Check("provider stall cannot indefinitely preserve a lane",!HeaderRefreshPolicy.CanPresent(1200,400,1100)
            &&!HeaderRefreshPolicy.CanPresent(2100,2000,100));
        Check("clock reversal cannot validate a pending refresh",!HeaderRefreshPolicy.CanPresent(-1,400,20)
            &&!HeaderRefreshPolicy.CanPresent(450,400,-1));
        var metricWidths=new[]{300d,200d,100d};
        var fitBoundary=OverlayLayoutCalculator.GetCapsuleSizeForText(300,96,100).Width;
        Check("digit jitter near a threshold retains the compact variant",HeaderRefreshPolicy.StableVariant(0,1,metricWidths,fitBoundary+2,96,100)==1);
        Check("real extra room restores the expanded variant",HeaderRefreshPolicy.StableVariant(0,1,metricWidths,fitBoundary+16,96,100)==0);
        Check("narrowing never delays a necessary shrink",HeaderRefreshPolicy.StableVariant(2,0,metricWidths,150,96,100)==2);
        Check("brief session loading reserves width without retaining data",HeaderRefreshPolicy.LoadingWidth(134,true,1214)==1214);
        Check("completed or stalled loading releases its width reservation",HeaderRefreshPolicy.LoadingWidth(134,false,1214)==0
            &&HeaderRefreshPolicy.LoadingWidth(1001,true,1214)==0&&HeaderRefreshPolicy.LoadingWidth(-1,true,1214)==0);
        var fallbackBudget=HeaderRefreshPolicy.FreshnessBudget(500,200);
        // Production's one-read-at-a-time fallback starts at 0,500,1000... and completes 200ms later.
        // The old 400-ms lease hid the strip on every cycle, despite every read succeeding.
        var steadyAges=Enumerable.Range(4,196).Select(t=>t*50).Select(now=>now-((now-200)/500)*500).ToArray();
        Check("successful fallback refresh never blinks between 500ms/200ms reads",steadyAges.All(age=>HeaderRefreshPolicy.IsFresh(age,fallbackBudget)));
        Check("captured fallback schedule reproduces the old expiry flicker",steadyAges.Any(age=>!HeaderRefreshPolicy.IsFresh(age)));
        Check("fallback geometry still expires after its bounded grace",!HeaderRefreshPolicy.IsFresh(fallbackBudget+1,fallbackBudget));
        Check("fast cached reads keep their short expiry",HeaderRefreshPolicy.FreshnessBudget(100,1)==400);
        Check("a slow single-flight read budgets both current and next read",HeaderRefreshPolicy.IsFresh(1650,HeaderRefreshPolicy.FreshnessBudget(500,800)));
        Check("an unresponsive provider never creates an unlimited geometry lease",HeaderRefreshPolicy.FreshnessBudget(500,10000)==2000);
        var nativeHost=new IntRect(0,0,2560,1392);
        Check("client-layout location notifications do not hide an unchanged host",!HeaderRefreshPolicy.HostEventRequiresHide(HostWindowEventKind.LocationChange,nativeHost,nativeHost));
        Check("actual host resize still invalidates placement immediately",HeaderRefreshPolicy.HostEventRequiresHide(HostWindowEventKind.LocationChange,nativeHost,nativeHost with{Width=2000}));
        Check("actual host movement still invalidates placement immediately",HeaderRefreshPolicy.HostEventRequiresHide(HostWindowEventKind.LocationChange,nativeHost,nativeHost with{X=100}));
        Check("minimize and drag start hide regardless of unchanged rect",HeaderRefreshPolicy.HostEventRequiresHide(HostWindowEventKind.MinimizeStart,nativeHost,nativeHost)
            && HeaderRefreshPolicy.HostEventRequiresHide(HostWindowEventKind.MovesizeStart,nativeHost,nativeHost));
        Check("failed host validation never bypasses a hide",HeaderRefreshPolicy.HostEventRequiresHide(HostWindowEventKind.LocationChange,nativeHost,null));
        foreach (var dpi in new[] { 96u, 120u, 144u, 192u })
        {
            var factor = dpi / 96d;
            IntRect R(int x, int y, int w, int h) => new(-1800+(int)(x*factor), -200+(int)(y*factor), (int)(w*factor),(int)(h*factor));
            var bounds = R(0,0,2048,1300);
            var host = new CodexWindowInfo(new IntPtr(1),bounds,bounds,null,bounds,dpi,default);
            TopBarNode N(int parent,string kind,string name,string id,int x,int y,int w,int h)
                => new(parent,kind,name,id,R(x,y,w,h));
            // Mirrors the reported split layout: chat title on left, browser New tab on right.
            var split = new TopBarNode[] {
                N(-1,"Document","Current chat","RootWebArea",0,0,2048,1300),
                N(0,"Group","","",0,44,1024,52),
                N(1,"Text","Current chat","",48,60,220,20),
                N(1,"Button","Chat actions","",952,56,28,28),
                N(1,"Button","Pin summary panel","",986,56,28,28),
                N(0,"Group","","",1032,44,1016,52),
                N(5,"TabItem","新标签页","browser-tab",1040,54,220,32),
                N(5,"Button","新标签页","",1270,56,28,28)
            };
            var chosen = TopBarDockTracker.SelectHeader(host,new(split,"Current chat",true,""));
            Check($"split header uses chat title, never the browser new-tab ({dpi})",
                chosen.Source == "chat title row" && !chosen.Lane.IsEmpty
                && chosen.Lane.Left == split[2].Bounds.Right + ManualAttachmentRules.DipToPixels(8,dpi)
                && chosen.Lane.Right < split[3].Bounds.Left);
            var nestedSharedBand = new TopBarNode[] {
                N(-1,"Document","Current chat","RootWebArea",0,0,2048,1300),
                N(0,"Group","","",0,44,2048,52),
                N(1,"Group","","",0,44,500,52),
                N(2,"Text","Current chat","",48,60,220,20)
            };
            var sharedBand = TopBarDockTracker.SelectHeader(host,new(nestedSharedBand,"Current chat",true,""));
            Check($"nested narrow chat row selects the wider shared top band ({dpi})",
                sharedBand.HeaderBounds == nestedSharedBand[1].Bounds
                && sharedBand.Lane.Width > ManualAttachmentRules.DipToPixels(1000,dpi));
            var matchingBrowserTitle = split.Append(N(6,"Text","Current chat","",1050,54,200,20)).ToArray();
            Check($"browser tab title cannot impersonate the identically named chat ({dpi})",
                TopBarDockTracker.SelectHeader(host,new(matchingBrowserTitle,"Current chat",true,"")).Lane == chosen.Lane);
            // A scrolled transcript reports unclipped text overlapping the accessible top bar.
            // With the browser panel closed, that text moves right of the title and used to
            // consume the lane. The chat toolbar is a separate branch from the transcript.
            TopBarFrame CapturedLayout(bool browserOpen)
            {
                var toolbarRight = browserOpen ? 1380 : 2000;
                var transcriptX = browserOpen ? 350 : 840;
                return new([
                    split[0],
                    N(0,"Group","","",200,44,1848,52),
                    N(1,"ToolBar","","",208,44,toolbarRight-208,52),
                    N(2,"Button","Current chat","radix-title",216,56,251,28),
                    N(2,"Button","Share","",toolbarRight-63,56,29,28),
                    N(2,"Button","Pin summary panel","",toolbarRight-29,56,29,28),
                    N(1,browserOpen?"TabItem":"Button",browserOpen?"New tab":"Show tabs",
                        browserOpen?"browser-tab":"",toolbarRight+12,53,browserOpen?239:28,33),
                    N(0,"Group","","",transcriptX,65,400,47),
                    N(7,"Text","Transcript","",transcriptX,67,400,42),
                    N(7,"Text","Current chat","",transcriptX,69,220,20)
                ],"Current chat",true,"");
            }
            var closedFrame = CapturedLayout(browserOpen: false);
            var openFrame = CapturedLayout(browserOpen: true);
            var closedBrowser = TopBarDockTracker.SelectHeader(host,closedFrame);
            var openBrowser = TopBarDockTracker.SelectHeader(host,openFrame);
            Check($"scrolled transcript cannot narrow the closed browser toolbar ({dpi})",
                closedBrowser.HeaderNode == 2 && openBrowser.HeaderNode == 2
                && closedBrowser.Lane.Right == closedFrame.Nodes[4].Bounds.Left - ManualAttachmentRules.DipToPixels(8,dpi)
                && openBrowser.Lane.Right == openFrame.Nodes[4].Bounds.Left - ManualAttachmentRules.DipToPixels(8,dpi));
            Check($"cached toolbar excludes transcript and preserves the chat pane boundary ({dpi})",
                TopBarDockTracker.FindCacheRoot(host,closedFrame,closedBrowser) == 2
                && TopBarDockTracker.FindCacheRoot(host,openFrame,openBrowser) == 2);
            double[] browserWidths = [1020,760,350];
            var expanded = TopBarDockTracker.CalculateLayout(host,closedBrowser.Lane,browserWidths,100,out var expandedVariant);
            var collapsed = TopBarDockTracker.CalculateLayout(host,openBrowser.Lane,browserWidths,100,out var collapsedVariant);
            Check($"same metrics expand when the browser panel gives the chat more room ({dpi})",
                expanded is not null && expandedVariant == 0 && collapsed is not null && collapsedVariant == 1);
            var full = split.Take(5).ToArray();
            full[1] = full[1] with { Bounds=R(0,44,2048,52) };
            full[3] = full[3] with { Bounds=R(1976,56,28,28) };
            full[4] = full[4] with { Bounds=R(2010,56,28,28) };
            var restored = TopBarDockTracker.SelectHeader(host,new(full,"Current chat",true,""));
            var cachedSubtree=full.Skip(1).Select(n=>n with{Parent=n.Parent-1}).ToArray();
            Check($"cached header subtree preserves full-tree selection ({dpi})",
                TopBarDockTracker.SelectHeader(host,new(cachedSubtree,"Current chat",true,"")).Lane==restored.Lane);
            var newButton=cachedSubtree.Append(N(0,"Button","New sidebar action","",900,56,28,28)).ToArray();
            Check($"cached header sees newly inserted sidebar controls ({dpi})",
                TopBarDockTracker.SelectHeader(host,new(newButton,"Current chat",true,"")).Lane.Right
                    ==newButton[^1].Bounds.Left-ManualAttachmentRules.DipToPixels(8,dpi));
            Check($"full chat header displays without any new-tab button ({dpi})",
                restored.Source == "chat title row" && !restored.Lane.IsEmpty
                && restored.Lane.Left == chosen.Lane.Left && restored.Lane.Width > chosen.Lane.Width);
            using (var form = new TokenStripForm())
            {
                var snapshot = new TokenSnapshot("header-test","",23000000,22000000,21000000,1000000,
                    0,100000,475000,DateTime.UtcNow,Tps:97,Model:"gpt-6.1-sol",AgentSpeeds:[]);
                form.SetPresentation(OverlayPresentationBuilder.Create(snapshot,DisplayField.Tps,DisplayField.Total,DisplayFieldRules.PrimaryStripMask));
                var initialLayout=TopBarDockTracker.CalculateLayout(host,restored.Lane,form.MeasureCapsuleWidthsDip(dpi),100,out var firstVariant)!;
                var loadingLayout=TopBarDockTracker.CalculateLayout(host,chosen.Lane,new[]{150d},100,out _,initialLayout.WindowBounds.Width);
                Check($"loading reservation cannot cross the newly narrowed pane ({dpi})",loadingLayout is not null
                    &&loadingLayout.WindowBounds.Left==chosen.Lane.Left&&loadingLayout.WindowBounds.Right<=chosen.Lane.Right
                    &&loadingLayout.WindowBounds.Width==Math.Min(chosen.Lane.Width,initialLayout.WindowBounds.Width));
                form.SetCapsuleVariant(firstVariant);form.ApplyLayout(initialLayout);_ = form.Handle;
                var uploads=form.SurfaceUploadCount;
                using(form.DeferSurfaceUpdates())
                {
                    form.SetPresentation(OverlayPresentationBuilder.Create(snapshot with{Tps=99},DisplayField.Tps,DisplayField.Total,DisplayFieldRules.PrimaryStripMask));
                    form.SetCapsuleVariant(2);form.ApplyLayout(initialLayout);form.RefreshSurface();
                    Check($"new data, verbosity and geometry never upload an intermediate frame ({dpi})",form.SurfaceUploadCount==uploads);
                }
                Check($"combined header changes upload exactly one final surface ({dpi})",form.SurfaceUploadCount==uploads+1);
                using(form.DeferSurfaceUpdates()){}
                Check($"unchanged frame performs no surface upload ({dpi})",form.SurfaceUploadCount==uploads+1);
                foreach (var selected in new[] { chosen, restored })
                {
                    var layout = TopBarDockTracker.CalculateLayout(host,selected.Lane,form.MeasureCapsuleWidthsDip(dpi),100,out _);
                    Check($"production metrics fit {selected.Lane.Width}px chat header without crossing panes ({dpi})",
                        layout is not null && layout.WindowBounds.Left == selected.Lane.Left
                        && layout.WindowBounds.Right <= selected.Lane.Right);
                }
                // The HWND rectangle stays unchanged while a content/browser sidebar opens/closes.
                // Repeated shrink/expand frames must each select their own lane and fitting variant.
                var lastRight=0;
                foreach(var paneWidth in new[]{2048,1600,1200,1024,760,1024,1600,2048})
                {
                    var transition=full.ToArray();transition[1]=transition[1] with{Bounds=R(0,44,paneWidth,52)};
                    transition[3]=transition[3] with{Bounds=R(paneWidth-72,56,28,28)};
                    transition[4]=transition[4] with{Bounds=R(paneWidth-38,56,28,28)};
                    var lane=TopBarDockTracker.SelectHeader(host,new(transition,"Current chat",true,""));
                    var layout=TopBarDockTracker.CalculateLayout(host,lane.Lane,form.MeasureCapsuleWidthsDip(dpi),100,out _);
                    Check($"sidebar width {paneWidth} immediately refits within the chat pane ({dpi}), previous right {lastRight}",
                        layout is not null && layout.WindowBounds.Right<=transition[3].Bounds.Left-ManualAttachmentRules.DipToPixels(8,dpi)
                        && layout.WindowBounds.Left==chosen.Lane.Left);
                    lastRight=layout?.WindowBounds.Right??0;
                }
            }
            var noActions = split.Where((_,i) => i != 3 && i != 4).Take(3).ToArray();
            var boundary = TopBarDockTracker.SelectHeader(host,new(noActions,"Current chat",true,""));
            Check($"chat pane boundary limits placement even without trailing buttons ({dpi})",
                boundary.Lane.Right == split[1].Bounds.Right - ManualAttachmentRules.DipToPixels(8,dpi));
            var browserOnly = new[] { split[0],split[5] with { Parent=0 },split[6] with { Parent=1 },split[7] with { Parent=1 } };
            Check($"browser-only new-tab controls cannot impersonate a chat header ({dpi})",
                TopBarDockTracker.SelectHeader(host,new(browserOnly,"Current chat",true,"")).Lane.IsEmpty);
            var normal = new TopBarNode[] {
                split[0],N(0,"Group","","",0,44,2048,52),
                N(1,"TabItem","Current chat","id-chat-tab",20,54,220,32),
                N(1,"TabItem","Plan.md","app-shell-tab:1",260,54,230,32),
                N(1,"Button","新标签页","",500,56,28,28),
                N(1,"Button","Pin summary","",1980,56,28,28),
                N(0,"Group","","",1040,44,1008,52),
                N(6,"Button","新标签页","",1300,56,28,28)
            };
            var tabs = TopBarDockTracker.SelectHeader(host,new(normal,"Current chat",true,""));
            Check($"cache refuses a subtree that omits a sibling browser obstacle ({dpi})",
                TopBarDockTracker.FindCacheRoot(host,new(normal,"Current chat",true,""),tabs)<0);
            var shared=new List<TopBarNode>{normal[0],N(0,"Group","","shared-top-band",0,44,2048,52)};
            shared.AddRange(normal.Skip(1).Select(n=>n with{Parent=n.Parent==0?1:n.Parent+1}));
            var sharedFrame=new TopBarFrame(shared,"Current chat",true,"");
            Check($"cache covers chat and browser controls in their shared top band ({dpi})",
                TopBarDockTracker.FindCacheRoot(host,sharedFrame,TopBarDockTracker.SelectHeader(host,sharedFrame))==1);
            Check($"normal chat-tab header keeps its own plus anchor despite duplicate names ({dpi})",
                tabs.Source == "chat tab row" && tabs.Lane.Left == normal[4].Bounds.Right + ManualAttachmentRules.DipToPixels(8,dpi));
            var translated = normal.ToArray();
            translated[4] = translated[4] with { Name="新建标签页" };
            Check($"alternate new-tab label still stays within the verified chat row ({dpi})",
                TopBarDockTracker.SelectHeader(host,new(translated,"Current chat",true,"")).Lane == tabs.Lane);
            var frame = new TopBarFrame(normal,"Current chat",false,"partial read");
            Check($"partial header traversal never publishes a guessed placement ({dpi})",
                TopBarDockTracker.SelectHeader(host,frame).Lane.IsEmpty);
        }
        return results;
    }
}
