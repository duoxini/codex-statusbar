namespace CodexStatusbar;

internal static class DesktopSurfaceClassifierTests
{
    private const string DotFooter = "conversation-footer translate-x-[calc(var(--orbit-messages-content-x,0)*1px)]";

    private static IntRect R(int x, int y, int width, int height) => new(x, y, width, height);

    private static ComposerSurface Surface(string panelId, string classes, int x = 0,
        bool mainDocument = true, bool visible = true, bool inSidebar = false)
        => new(panelId, R(x, 0, 800, 700), new[] { classes },
            mainDocument, visible, inSidebar);

    internal static IReadOnlyList<(string Name, bool Passed)> Evaluate()
    {
        var checks = new List<(string Name, bool Passed)>();
        void Check(string name, bool passed) => checks.Add((name, passed));

        var dot = DesktopSurfaceClassifier.Classify(new[]
        {
            Surface("left-chat-panel", DotFooter)
        });
        Check("live Dot footer marker identifies the messaging surface",
            dot.UnsupportedDot && dot.Kind == "dot-messaging" && dot.PrimaryPanelId == "left-chat-panel");

        var ordinary = DesktopSurfaceClassifier.Classify(new[]
        {
            Surface("left-chat-panel", "thread-scroll-container")
        });
        Check("ordinary transcript scroll container is not Dot",
            !ordinary.UnsupportedDot && ordinary.Kind == "conversation");

        var titleOnly = DesktopSurfaceClassifier.Classify(new[]
        {
            Surface("left-chat-panel", "chat-title dot")
        });
        Check("title or visible name text does not classify Dot",
            !titleOnly.UnsupportedDot && titleOnly.Kind == "unknown");

        var embedded = DesktopSurfaceClassifier.Classify(new[]
        {
            Surface("left-chat-panel", DotFooter, mainDocument: false)
        });
        var offscreen = DesktopSurfaceClassifier.Classify(new[]
        {
            Surface("left-chat-panel", DotFooter, visible: false)
        });
        var sidebar = DesktopSurfaceClassifier.Classify(new[]
        {
            Surface("left-chat-panel", DotFooter, inSidebar: true)
        });
        Check("embedded document, offscreen composer, and sidebar composer are excluded",
            embedded.Kind == "unknown" && offscreen.Kind == "unknown" && sidebar.Kind == "unknown");

        var split = DesktopSurfaceClassifier.Classify(new[]
        {
            Surface("left-chat-panel", "thread-scroll-container", x: 0),
            Surface("right-chat-panel", DotFooter, x: 900)
        });
        Check("right Dot pane does not hide the ordinary left primary pane",
            !split.UnsupportedDot && split.Kind == "conversation" && split.PrimaryPanelId == "left-chat-panel");

        var multipleEditors = DesktopSurfaceClassifier.Classify(new[]
        {
            Surface("left-chat-panel", "thread-scroll-container"),
            Surface("left-chat-panel", DotFooter)
        });
        Check("Dot marker on any editor in the primary pane is recognized",
            multipleEditors.UnsupportedDot && multipleEditors.ComposerCount == 2);

        var panelOnly = DesktopSurfaceClassifier.Classify(new[]
        {
            Surface("left-chat-panel", "")
        });
        var variableOnly = DesktopSurfaceClassifier.Classify(new[]
        {
            Surface("left-chat-panel", "translate-x-[calc(var(--orbit-messages-content-x,0)*1px)]")
        });
        Check("chat-panel id or isolated Orbit variable is insufficient",
            !panelOnly.UnsupportedDot && !variableOnly.UnsupportedDot);

        var noPane = DesktopSurfaceClassifier.Classify(new[]
        {
            Surface("", DotFooter)
        });
        var noEditors = DesktopSurfaceClassifier.Classify(Array.Empty<ComposerSurface>());
        Check("missing pane or missing editor produces unknown",
            noPane.Kind == "unknown" && noEditors.Kind == "unknown"
            && noPane.PrimaryPanelId is null && noEditors.PrimaryPanelId is null);

        var retained = DesktopSurfaceClassifier.Merge(dot,
            new DesktopSurfaceScan(false, "unknown", null, 0, ReadMs: 12));
        var cleared = DesktopSurfaceClassifier.Merge(dot, ordinary);
        Check("unknown scan retains recognized Dot while explicit conversation clears it",
            retained.UnsupportedDot && retained.Kind == "dot-messaging" && retained.ReadMs == 12
            && !cleared.UnsupportedDot && cleared.Kind == "conversation");

        return checks;
    }
}
