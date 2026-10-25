using System.Windows.Automation;

namespace CodexStatusbar;

internal sealed record ComposerSurface(string PanelId,IntRect Bounds,IReadOnlyList<string> AncestorClasses,
    bool MainDocument=true,bool Visible=true,bool InSidebar=false);
internal sealed record DesktopSurfaceScan(bool UnsupportedDot,string Kind,string? PrimaryPanelId,int ComposerCount,long ReadMs=0);

// Classify the actual visible composer, not a translated title, sidebar navigation label or transcript text.
internal static class DesktopSurfaceClassifier
{
    internal static bool IsDotFooter(string className)=>className.Split(' ',StringSplitOptions.RemoveEmptyEntries)
        .Contains("conversation-footer",StringComparer.Ordinal)
        &&className.Contains("--orbit-messages-content-x",StringComparison.Ordinal);

    internal static DesktopSurfaceScan Classify(IReadOnlyList<ComposerSurface> composers)
    {
        var eligible=composers.Where(c=>c.MainDocument&&c.Visible&&!c.InSidebar
            &&c.PanelId.EndsWith("-chat-panel",StringComparison.Ordinal)&&!c.Bounds.IsEmpty).ToArray();
        var primary=eligible.OrderBy(c=>c.Bounds.Left).ThenBy(c=>c.Bounds.Top).FirstOrDefault();
        if(primary is null)return new(false,"unknown",null,0);
        var inPanel=eligible.Where(c=>c.PanelId==primary.PanelId).ToArray();
        var dot=inPanel.Any(c=>c.AncestorClasses.Any(IsDotFooter));
        var conversation=inPanel.Any(c=>c.AncestorClasses.Any(s=>s.Split(' ',StringSplitOptions.RemoveEmptyEntries)
            .Contains("thread-scroll-container",StringComparer.Ordinal)));
        return new(dot,dot?"dot-messaging":conversation?"conversation":"unknown",primary.PanelId,inPanel.Length);
    }
    internal static DesktopSurfaceScan Merge(DesktopSurfaceScan? previous,DesktopSurfaceScan current)=>
        current.Kind=="unknown"&&previous?.UnsupportedDot==true?previous with{ReadMs=current.ReadMs}:current;

    internal static DesktopSurfaceScan Read(AutomationElement document)
    {
        var started=Environment.TickCount64;
        var request=new CacheRequest{TreeScope=TreeScope.Element,TreeFilter=Automation.RawViewCondition};
        foreach(var property in new[]{AutomationElement.ControlTypeProperty,AutomationElement.ClassNameProperty,
            AutomationElement.AutomationIdProperty,AutomationElement.IsOffscreenProperty,AutomationElement.BoundingRectangleProperty})request.Add(property);
        AutomationElementCollection edits;
        using(request.Activate())edits=document.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit));
        var composers=new List<ComposerSurface>();
        foreach(AutomationElement edit in edits.Cast<AutomationElement>().Take(64))
        {
            if(edit.Cached.IsOffscreen)continue;
            var classes=new List<string>();var element=edit;var panelId="";var bounds=default(IntRect);
            var main=false;var visible=true;var sidebar=false;
            for(var depth=0;depth<32;depth++)
            {
                var parent=TreeWalker.RawViewWalker.GetParent(element,request);
                if(parent is null)break;
                var current=parent.Cached;
                // An embedded browser document cannot impersonate the app's primary chat.
                if(current.ControlType==ControlType.Document){main=parent.Equals(document);break;}
                visible&=!current.IsOffscreen;
                sidebar|=current.AutomationId=="app-shell-sidebar";
                classes.Add(current.ClassName);
                if(panelId.Length==0&&current.AutomationId.EndsWith("-chat-panel",StringComparison.Ordinal))
                {
                    panelId=current.AutomationId;var r=current.BoundingRectangle;
                    if(!r.IsEmpty)bounds=new((int)r.X,(int)r.Y,(int)r.Width,(int)r.Height);
                }
                element=parent;
            }
            composers.Add(new(panelId,bounds,classes,main,visible,sidebar));
        }
        return Classify(composers) with{ReadMs=Environment.TickCount64-started};
    }
}
