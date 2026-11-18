using System.Text;
using System.Text.Json;

namespace CodexStatusbar;

internal static class AgentSpeedsTests
{
    internal static IReadOnlyList<(string Name, bool Passed)> Evaluate()
    {
        var results = new List<(string, bool)>();
        void Check(string name, bool passed) => results.Add((name, passed));
        Check("subagent parent comes from structured metadata", StateDatabase.ReadParentId(
            "{\"subagent\":{\"thread_spawn\":{\"parent_thread_id\":\"root\"}}}") == "root");
        Check("bad or non-agent metadata cannot bind a child", StateDatabase.ReadParentId("cli") is null
            && StateDatabase.ReadParentId("{}") is null && StateDatabase.ReadParentId("{\"subagent\":false}") is null);
        var catalog = new[] { new AgentThreadRecord("child", "root", "", "luna"),
            new AgentThreadRecord("grandchild", "child", "", "sol"),
            new AgentThreadRecord("other", "other-root", "", "luna"), new AgentThreadRecord("root", "grandchild", "", "sol") };
        Check("descendant graph excludes other roots and terminates cycles",
            AgentSpeedMonitor.Descendants("root", catalog).Select(a => a.Id).Order().SequenceEqual(new[] { "child", "grandchild" }));
        AgentThreadSpeed Agent(string id, string model, long tokens, long milliseconds)
        {
            var state = new RolloutStreamState { Model=model, CurrentTurnStartedUtc=DateTime.UtcNow };
            var t = state.Tps; t.BeginTurn("turn", true, 0, true);
            t.ObserveModelOutputItem(1000, 1000 + milliseconds); t.ObserveTurnUsageOutput(tokens);
            t.RefreshMeasurement(); return AgentSpeedMonitor.Describe(new(id,"root","",model,id),state);
        }
        var independent = new[] { Agent("a","luna",100,1000), Agent("b","luna",100,3000), Agent("c","sol",200,1000) };
        Check("same-model children retain independent rates and identities",
            independent.Length == 3 && independent[0].Tps == 100 && Math.Abs(independent[1].Tps!.Value-100d/3)<.001);
        Check("different child models remain independent", independent[2].Tps == 200);
        Check("missing child timing never becomes a guessed mean",
            AgentSpeedMonitor.Describe(new("missing","root","","luna"),new RolloutStreamState()).Tps is null);
        var root = Path.Combine(Path.GetTempPath(), "CodexStatusbar-AgentSpeeds-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var start = new DateTime(2026, 10, 18, 0, 0, 0, DateTimeKind.Utc);
            string Write(string id, DateTime turnStart, string model, int output, int duration)
            {
                var path = Path.Combine(root, id + ".jsonl");
                var records = new object[] {
                    new { type="session_meta", payload=new { id } },
                    new { type="turn_context", payload=new { model } },
                    new { type="event_msg", timestamp=turnStart.ToString("o"), payload=new { type="task_started", turn_id="turn" } },
                    new { type="event_msg", payload=new { type="item_completed", turn_id="turn", item=new { type="AgentMessage" }, started_at_ms=1000, completed_at_ms=1000+duration } },
                    new { type="event_msg", payload=new { type="token_count", info=new {
                        total_token_usage=new { input_tokens=10, output_tokens=output, total_tokens=10+output },
                        last_token_usage=new { input_tokens=10, output_tokens=output, total_tokens=10+output } } } },
                    new { type="event_msg", payload=new { type="task_complete", turn_id="turn", duration_ms=duration } }
                };
                File.WriteAllText(path, string.Join('\n', records.Select(r => JsonSerializer.Serialize(r))) + "\n", new UTF8Encoding(false));
                return path;
            }
            var children = new[] { new AgentThreadRecord("a", "main", Write("a", start.AddSeconds(1), "luna", 100, 1000), "fallback"),
                new AgentThreadRecord("old", "main", Write("old", start.AddDays(-1), "luna", 999, 1000), "fallback"),
                new AgentThreadRecord("foreign", "elsewhere", Write("foreign", start.AddSeconds(1), "astra", 999, 1000), "fallback") };
            var monitor = new AgentSpeedMonitor(root, () => children);
            File.SetLastWriteTimeUtc(children[0].Path, start.AddDays(-2));
            var snapshot = new TokenSnapshot("main", "", 300, 200, 100, 100, 0, 0, 1000, start,
                Tps: 200, Source: "forced", Model: "sol", TurnStartedUtc: start);
            var decorated = monitor.Apply(snapshot);
            Check("real rollout parser scopes child speed to current parent turn and model",
                decorated.AgentSpeeds is [{ Model: "luna", ThreadId: "a", Tps: 100 }]);
            Check("reused open child logs survive stale filesystem modification timestamps",
                decorated.AgentSpeeds?.Single().Tps == 100);
            Check("decorating children preserves parent rate and usage", decorated.Tps == 200 && decorated.TotalTokens == 300);
            Check("new parent turn clears old child readings", monitor.Apply(snapshot with { TurnStartedUtc=start.AddHours(1) }).AgentSpeeds?.Count == 0);
            var variants = OverlayPresentationBuilder.BuildMetricVariants(decorated);
            Check("ended children show a summary instead of a historical live-looking rate",
                variants[0].Any(m => m.Label == "主 sol" && m.Value == "200 tok/s")
                && variants[0].Any(m => m.ChildAgent && m.Value=="1 已结束 ▾" && m.AvatarThreadIds?.Single()=="a")
                && !variants.SelectMany(v=>v).Any(m=>m.ChildAgent&&m.Value.Contains("tok/s")));
            decorated=decorated with{AgentSpeeds=decorated.AgentSpeeds!.Select(a=>a with{Streaming=true,State="运行中"}).ToArray()};
            variants=OverlayPresentationBuilder.BuildMetricVariants(decorated);
            Check("running main and child speeds remain explicitly separate",variants[0].Any(m=>m.Label=="子 luna"&&m.Value=="100 tok/s"));
            var area = new IntRect(0, 0, 2000, 1000);
            var host = new CodexWindowInfo(new IntPtr(1), area, area, null, area, 96, default);
            using var form = new TokenStripForm();
            form.SetPresentation(OverlayPresentationBuilder.Create(decorated, DisplayField.Tps, DisplayField.Total, DisplayFieldRules.PrimaryStripMask));
            var layout = TopBarDockTracker.CalculateLayout(host, new IntRect(500, 60, 356, 24), form.MeasureCapsuleWidthsDip(96), 100, out var chosen);
            Check("narrow header retains distinct main and child rates", layout is not null
                && variants[chosen].Count(m => m.Icon == StripIcon.Speed) == 2 && layout.WindowBounds.Left == 500);
            var multiple = decorated with { Model="gpt-6.1-sol", AgentSpeeds=
                [new("a","Alpha","gpt-6-luna",82,true,true,"运行中"),
                 new("b","Beta","gpt-6-luna",131,false,false,"已结束")] };
            var multiPresentation = OverlayPresentationBuilder.Create(multiple, DisplayField.Tps, DisplayField.Total, DisplayFieldRules.PrimaryStripMask);
            form.SetPresentation(multiPresentation);
            layout = TopBarDockTracker.CalculateLayout(host, new IntRect(500, 60, 356, 24), form.MeasureCapsuleWidthsDip(96), 100, out chosen);
            Check("356-DIP header keeps independent primary child plus overflow count",
                layout is not null && multiPresentation.MetricVariants![chosen].Count(m => m.Icon == StripIcon.Speed) == 2
                && multiPresentation.MetricVariants[chosen].Any(m => m.ChildAgent && m.Value.Contains("+1")));
            layout = TopBarDockTracker.CalculateLayout(host, new IntRect(500,60,276,24), form.MeasureCapsuleWidthsDip(96), 100, out chosen);
            Check("very narrow header retains main and primary child with hover access",
                layout is not null && multiPresentation.MetricVariants![chosen].Count(m => m.Icon == StripIcon.Speed) == 2);
            Check("same-model speeds are never combined into x2 rate",
                multiPresentation.MetricVariants![0].Any(m => m.ChildAgent && m.Value.StartsWith("最近 ~82 tok/s"))
                && !multiPresentation.CapsuleText!.Contains("×"));
            var inactiveFirst = multiple.AgentSpeeds!.Select(a => a with { Streaming=a.ThreadId=="b" }).ToArray();
            Check("strip prioritizes a running child without changing list identity/order",
                AgentSpeedMonitor.PrimaryIndex(inactiveFirst) == 1);
            Check("popup lists active agents first without mixing identities or rates",
                AgentSpeedMonitor.DisplayOrder(inactiveFirst).Select(a=>a.ThreadId).SequenceEqual(new[]{"b","a"})
                &&AgentSpeedMonitor.DisplayOrder(inactiveFirst)[0].Tps==131);
            Check("waiting child metadata cannot be reported as successful completion",
                OverlayPresentationBuilder.BuildMetricVariants(decorated with{AgentSpeeds=[new("pending","Waiting","luna",null,false,false,"等待数据")]})[0]
                    .Any(m=>m.ChildAgent&&m.Value=="1 待更新 ▾"));
            Check("new response without valid timing is labelled sampling rather than zero speed",
                OverlayPresentationBuilder.BuildMetricVariants(decorated with{Tps=null,Streaming=true})
                    .SelectMany(v=>v).Where(m=>m.Icon==StripIcon.Speed&&!m.ChildAgent).All(m=>m.Value=="采样中"));
        }
        finally { Directory.Delete(root, true); }
        return results;
    }
}
