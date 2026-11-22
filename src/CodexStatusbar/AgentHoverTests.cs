using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CodexStatusbar;

internal static class AgentHoverTests
{
    internal static IReadOnlyList<(string Name, bool Passed)> Evaluate()
    {
        var checks=new List<(string,bool)>();
        void Check(string name,bool passed)=>checks.Add((name,passed));
        var hover=new AgentHoverState();
        Check("metric hover waits 250ms before opening", !hover.Sample(true,true,false,0) && !hover.Sample(true,true,false,249));
        Check("metric hover opens after stable dwell",hover.Sample(true,true,false,250));
        Check("agent panel stays open while entering it",hover.Sample(true,false,true,400));
        Check("agent leave grace crosses gap without flicker",hover.Sample(true,false,false,500) && hover.Sample(true,false,true,650));
        Check("agent panel closes after leaving both regions",hover.Sample(true,false,false,700) && !hover.Sample(true,false,false,920));
        hover.Sample(true,true,false,1000);hover.Sample(true,true,false,1300);
        Check("focus/host loss closes agent panel immediately",!hover.Sample(false,true,true,1301));
        Check("new route requires a new dwell",!hover.Sample(true,true,false,1302));
        Check("Desktop task display name takes precedence over internal nickname",StateDatabase.ReadAgentName(
            "{\"subagent\":{\"thread_spawn\":{\"agent_nickname\":\"Aquinas\",\"agent_path\":\"/root/mihome_plugin_loader\"}}}")=="Mihome plugin loader");
        Check("Desktop humanizes mixed path separators and case",StateDatabase.ReadAgentName(null,path:" /root/parent_task/MASTER__switch--API/ ")=="Master switch api");
        Check("Desktop nickname remains a fallback without a usable task path",StateDatabase.ReadAgentName(null,path:"/root/",nickname:"Tesla")=="Tesla");
        Check("explicit Desktop display label preserves case and strips mention marker",StateDatabase.ReadAgentName(null," @My Agent ","/root/task","Tesla")=="My Agent");
        Check("malformed source retains independent database metadata",StateDatabase.ReadAgentName("{bad",path:"/root/master_switch")=="Master switch");
        Check("Desktop avatar identity matches captured Mihome and Master switch examples",
            DesktopAgentAvatar.IndexFor("01a14e9c-8e47-76d0-807c-f8c7c1ffc799")==5
            &&DesktopAgentAvatar.IndexFor("01a14e93-4611-7551-9138-6343f8a70912")==2);
        Check("both Desktop theme palettes contain every embedded avatar",Enumerable.Range(0,DesktopAgentAvatar.PaletteCount)
            .All(i=>new[]{false,true}.All(dark=>DesktopAgentAvatar.Get(((char)i).ToString(),dark).Size==new Size(96,96))));
        Check("agent control characters never reach UI labels",AgentSpeedMonitor.CleanName("A\r\nB","123")=="AB");
        var agents=Samples(25);
        using var panel=new AgentDetailsForm();
        panel.UpdateContent(agents,OverlayThemePalette.For(OverlayThemeKind.Light),1);
        panel.Bounds=AgentDetailsForm.OuterBounds(new(0,0,340,528),1);
        Check("agent popup renders eight independent rows at normal size",panel.VisibleRows==8);
        var firstSpeed = panel.SpeedAt(new Point(panel.Left + 310, panel.Top + 62));
        Check("child TPS hover resolves the displayed agent", firstSpeed?.Agent.ThreadId == agents[0].ThreadId);
        Check("child name is not a TPS hover target", panel.SpeedAt(new Point(panel.Left + 90, panel.Top + 62)) is null);
        panel.ScrollRows(100);
        Check("agent scrolling reaches the final sibling",panel.FirstRow==17);
        Check("child TPS hover follows pagination", panel.SpeedAt(new Point(panel.Left + 310, panel.Top + 62))?.Agent.ThreadId == AgentSpeedMonitor.DisplayOrder(agents)[17].ThreadId);
        panel.UpdateContent(agents.Select(a=>a with {Tps=91}).ToArray(),OverlayThemePalette.For(OverlayThemeKind.Light),1);
        Check("speed refresh preserves scroll position",panel.FirstRow==17);
        panel.Bounds=AgentDetailsForm.OuterBounds(new(0,0,340,248),1);
        Check("short hosts retain access to remaining children",panel.VisibleRows==3 && panel.FirstRow==17);
        panel.UpdateContent(Samples(2),OverlayThemePalette.For(OverlayThemeKind.Light),1);
        Check("child identity changes reset pagination",panel.FirstRow==0);
        var foreground=GetForegroundWindow();
        Check("agent panel has native no-activate style",panel.IsNonActivating);
        Check("agent panel has no native owner",!panel.HasNativeOwner);
        Check("agent panel uses per-pixel alpha without native clipping or classic shadow",panel.IsAlphaLayered
            && !panel.HasClassicShadow && panel.Region is null);
        Check("agent panel mouse activation request is rejected",panel.AcceptsMouseWithoutActivation());
        Check("agent panel handle creation preserves foreground",GetForegroundWindow()==foreground);
        foreach(var dpi in new[]{96u,120u,144u,192u})
        foreach(var offset in new[]{0,-2000})
        {
            var f=dpi/96f;
            var area=new Rectangle(offset,-100,1000,760);
            var anchor=new Rectangle(offset+800,10,160,24);
            var rect=AgentPopupLayout.Calculate(anchor,area,25,f);
            Check($"agent popup stays on host/monitor at {dpi} dpi and x={offset}",!rect.IsEmpty && area.Contains(rect));
            if(dpi==96) Check($"agent popup starts below anchor when room exists x={offset}",rect.Top==anchor.Bottom+4);
        }
        var above=AgentPopupLayout.Calculate(new(600,680,160,24),new(0,0,1000,760),25,1);
        Check("bottom docking opens agent panel above its anchor",above.Bottom<680);
        Check("too-short hosts do not paint a clipped agent panel",AgentPopupLayout.Calculate(new(5,5,100,20),new(0,0,200,80),2,1).IsEmpty);
        foreach(var dpi in new[]{96u,120u,144u,192u})
        foreach(var width in new[]{276,356,760})
        {
            var f=dpi/96d;
            var area=new IntRect(-2000,0,2400,1400);
            var host=new CodexWindowInfo(new(1),area,area,null,area,dpi,default);
            var snapshot=new TokenSnapshot("root","",100,80,20,20,0,0,1000,DateTime.UtcNow,
                Tps:100,Model:"gpt-6.1-sol",AgentSpeeds:Samples(2));
            using var strip=new TokenStripForm();
            strip.SetPresentation(OverlayPresentationBuilder.Create(snapshot,DisplayField.Tps,DisplayField.Total,DisplayFieldRules.PrimaryStripMask));
            var layout=TopBarDockTracker.CalculateLayout(host,new(-1800,50,(int)(width*f),(int)(24*f)),strip.MeasureCapsuleWidthsDip(dpi),100,out var variant);
            if(layout is null){Check($"agent hover has a fitting strip {dpi}/{width}",false);continue;}
            strip.ApplyLayout(layout);strip.SetCapsuleVariant(variant);
            var anchor=strip.ChildAgentScreenBounds();
            Check($"agent hover anchor uses fitted metric coordinates {dpi}/{width}",!anchor.IsEmpty && strip.Bounds.Contains(anchor)
                && anchor==strip.ChildAgentScreenBounds());
            var speedAnchor = strip.TpsScreenBounds();
            var childSpeedAnchor = strip.ChildTpsScreenBounds();
            Check($"child TPS value has a separate hover target {dpi}/{width}",
                !childSpeedAnchor.IsEmpty && anchor.Contains(childSpeedAnchor)
                && childSpeedAnchor.Right < anchor.Right && !childSpeedAnchor.IntersectsWith(speedAnchor));
            Check($"root TPS hover stays separate from child summary {dpi}/{width}",
                !speedAnchor.IsEmpty && strip.Bounds.Contains(speedAnchor) && !speedAnchor.IntersectsWith(anchor));
            _ = strip.Handle;
            Check($"agent hover preserves strip native click-through {dpi}/{width}",strip.IsClickThrough);
            strip.SetPresentation(OverlayPresentationBuilder.Create(snapshot with {AgentSpeeds=[]},DisplayField.Tps,DisplayField.Total,DisplayFieldRules.PrimaryStripMask));
            Check($"agent hover anchor clears on conversation change {dpi}/{width}",strip.ChildAgentScreenBounds().IsEmpty);
            Check($"child TPS target clears on conversation change {dpi}/{width}",strip.ChildTpsScreenBounds().IsEmpty);
            var ended=snapshot with{AgentSpeeds=Samples(3).Select(a=>a with{Streaming=false,State="已结束"}).ToArray()};
            strip.SetPresentation(OverlayPresentationBuilder.Create(ended,DisplayField.Tps,DisplayField.Total,DisplayFieldRules.PrimaryStripMask));
            layout=TopBarDockTracker.CalculateLayout(host,new(-1800,50,(int)(width*f),(int)(24*f)),strip.MeasureCapsuleWidthsDip(dpi),100,out variant);
            if(layout is not null){strip.ApplyLayout(layout);strip.SetCapsuleVariant(variant);}
            Check($"all-ended avatar summary retains a fitted hover target {dpi}/{width}",layout is not null
                && !strip.ChildAgentScreenBounds().IsEmpty&&strip.Bounds.Contains(strip.ChildAgentScreenBounds())
                && strip.CurrentCapsuleVariantText.Contains("已结束")&&!strip.CurrentCapsuleVariantText.Contains("+2"));
        }
        return checks;
    }
    internal static AgentThreadSpeed[] Samples(int count)=>Enumerable.Range(1,count).Select(i=>new AgentThreadSpeed(
        $"test-thread-{i:000000}",i==3?"检查构建与修复特别长的代理名称":"Worker "+i,
        i%3==0?"gpt-6.1-sol":"gpt-6-luna",i%4==0?null:72+i*7,i==2,i%4!=0,
        i%4==0?"已结束 · 计时不足":"运行中", Sample:i%4==0?null:new LocalSpeedSample(
            "sample-"+i,"test-turn","test-root",i%3==0?"gpt-6.1-sol":"gpt-6-luna",72+i*7,1000,DateTime.UtcNow.AddSeconds(-i*4)))).ToArray();
    internal static int Render(string output)
    {
        Directory.CreateDirectory(output);
        var checks=Evaluate();
        var files=new List<string>();
        foreach(var dpi in new[]{96u,120u,144u,192u})
        foreach(var theme in new[]{OverlayThemeKind.Light,OverlayThemeKind.Dark})
        foreach(var count in new[]{1,2,25})
        {
            var f=dpi/96f;var agents=Samples(count);
            var area=new Rectangle(0,0,(int)(1100*f),(int)(900*f));
            var rect=AgentPopupLayout.Calculate(new(100,60,180,24),area,count,f);
            using var panel=new AgentDetailsForm();panel.UpdateContent(agents,OverlayThemePalette.For(theme),f);panel.Bounds=AgentDetailsForm.OuterBounds(rect,f);
            if(count==25)panel.ScrollRows(100);
            var path=Path.Combine(output,$"agents-{count}-{theme}-{dpi}.png");
            using var bitmap=panel.RenderPreview();bitmap.Save(path,ImageFormat.Png);files.Add(path);
        }
        bool nativeShowPreservedFocus;
        using(var native=new AgentDetailsForm())
        {
            native.UpdateContent(Samples(2),OverlayThemePalette.For(OverlayThemeKind.Light),1);
            native.Bounds=AgentDetailsForm.OuterBounds(new(-30000,-30000,340,160),1);
            var before=GetForegroundWindow();var activations=0;
            native.Activated+=(_,_)=>activations++;
            native.Show();native.Update();
            nativeShowPreservedFocus=native.Visible && native.IsNonActivating && !native.HasNativeOwner
                && native.IsAlphaLayered && !native.HasClassicShadow && native.Region is null && native.LastSurfaceUploadSucceeded
                && GetForegroundWindow()==before && activations==0;
            native.Hide();
        }
        File.WriteAllText(Path.Combine(output,"agent-hover-report.json"),JsonSerializer.Serialize(new{
            Passed=checks.All(c=>c.Passed) && nativeShowPreservedFocus,Checks=checks.Select(c=>new{c.Name,c.Passed}),Files=files,
            NativeOffscreenShowPreservedFocus=nativeShowPreservedFocus,
            SyntheticData=true,LivePointerMoved=false},new JsonSerializerOptions{WriteIndented=true}));
        return checks.All(c=>c.Passed) && nativeShowPreservedFocus?0:1;
    }
    [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
}
