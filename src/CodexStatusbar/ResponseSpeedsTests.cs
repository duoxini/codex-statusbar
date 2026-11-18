using System.Text.Json;

namespace CodexStatusbar;

internal static class ResponseSpeedsTests
{
    private static readonly DateTime Epoch=new(2026,10,18,10,0,0,DateTimeKind.Utc);
    private static long Ms(int n)=>new DateTimeOffset(Epoch.AddMilliseconds(n)).ToUnixTimeMilliseconds();
    private static void Record(RolloutStreamState s,string type,object payload,int at)
        =>s.ObserveLine(JsonSerializer.Serialize(new{type,timestamp=Epoch.AddMilliseconds(at).ToString("o"),payload}));
    private static void Start(RolloutStreamState s,string turn="turn")
        =>Record(s,"event_msg",new{type="task_started",turn_id=turn},0);
    private static void Item(RolloutStreamState s,string type,int start,int end)
        =>Record(s,"event_msg",new{type="item_completed",turn_id="turn",item=new{type},started_at_ms=Ms(start),completed_at_ms=Ms(end)},end);
    private static void Usage(RolloutStreamState s,string id,long output,int at,string thread="child",string root="root-turn",long reasoning=0)
        =>Record(s,"token_usage_record",new{response_id=id,turn_id="turn",root_turn_id=root,thread_id=thread,
            usage=new{input_tokens=1000,cached_input_tokens=900,output_tokens=output,reasoning_output_tokens=reasoning,total_tokens=1000+output}},at);
    internal static IReadOnlyList<(string Name,bool Passed)> Evaluate()
    {
        var checks=new List<(string,bool)>();
        void Check(string name,bool passed)=>checks.Add((name,passed));
        var state=new RolloutStreamState{ReaderSessionIdentity="child",Model="gpt-6-luna"};
        Start(state);Item(state,"AgentMessage",1000,2000);Usage(state,"r1",100,2010);
        Check("complete response supplies its own exact numerator and time",state.DisplayTps==100
            &&state.ResponseSpeeds.Sample is{OutputTokens:100,ElapsedMs:1000,ResponseId:"r1"});
        Record(state,"response_item",new{type="custom_tool_call"},2500);Usage(state,"tool",250,2600);
        Check("tool response cannot inflate or erase the last valid sample",state.DisplayTps==100&&state.DisplayTpsHeld);
        Item(state,"CommandExecution",2700,9000);
        // Captured Aquinas response: first output start to last output end includes the 2-ms gap.
        Item(state,"Reasoning",10000,10153);Item(state,"AgentMessage",10155,11224);Usage(state,"aquinas",140,11240,reasoning:24);
        Check("valid response after tools recovers as approximate throughput",Near(state.DisplayTps,140000d/1224)&&state.DisplayTpsHeld);
        var saved=state.ResponseSpeeds.Sample;
        Usage(state,"aquinas",140,11250,reasoning:24);
        Check("duplicate explicit response id does not publish or clear again",ReferenceEquals(saved,state.ResponseSpeeds.Sample));
        Item(state,"AgentMessage",12000,14000);Usage(state,"same-count-new-id",140,14010);
        Check("identical usage in distinct responses is not deduplicated by values",state.DisplayTps==70);
        Record(state,"response_item",new{type="function_call"},14500);Usage(state,"tool2",2000,14600);
        Check("retained rate has a held marker and measurement timestamp",state.DisplayTps==70&&state.DisplayTpsHeld
            &&state.ResponseSpeeds.Sample!.MeasuredUtc==Epoch.AddMilliseconds(14010));
        Item(state,"AgentMessage",15000,15100);Usage(state,"too-short",1000,15110);
        Check("sub-500ms response does not create a spike",state.DisplayTps==70&&state.DisplayTpsHeld);
        Record(state,"event_msg",new{type="task_complete",turn_id="turn"},16000);
        Check("completed tool-heavy turn retains verifiable response speed",state.DisplayTps==70&&!state.Streaming);
        Start(state,"next-turn");
        Check("reused child retains its aged sample inside the same parent turn",state.DisplayTps==70&&state.DisplayTpsHeld);
        Usage(state,"new-root",10,17000,root:"different-root");
        Check("a changed parent turn invalidates current speed but keeps the last reliable sample",
            state.DisplayTps is null&&state.ResponseSpeeds.Sample is null&&state.ResponseSpeeds.RecentSample?.ResponseId=="same-count-new-id");
        var main=new RolloutStreamState{ReaderSessionIdentity="root",Model="gpt-6.1-sol"};
        Start(main);Item(main,"AgentMessage",1000,2000);Usage(main,"main-r1",100,2010,thread:"root",root:"turn");
        Start(main,"next-main-turn");
        Check("new main turn clears current speed but preserves recent response",main.DisplayTps is null
            &&main.ResponseSpeeds.Sample is null&&main.ResponseSpeeds.RecentSample?.ResponseId=="main-r1");
        main.ResponseSpeeds.Reset();
        Check("reset clears current and recent samples",main.ResponseSpeeds.Sample is null&&main.ResponseSpeeds.RecentSample is null);

        var partial=new RolloutStreamState{ReaderSessionIdentity="child",Model="gpt-6-luna"};
        Item(partial,"AgentMessage",1000,2000);Usage(partial,"partial",100,2010);
        Check("first partial-tail response cannot be assumed complete",partial.DisplayTps is null);
        Item(partial,"Reasoning",3000,4489);Item(partial,"AgentMessage",4492,6120);Usage(partial,"tesla",321,6140,reasoning:70);
        Check("next full response after a tail boundary is measurable",Near(partial.DisplayTps,321000d/3120)
            &&partial.CurrentTurnStartedUtc is null&&partial.ResponseSpeeds.RootTurnId=="root-turn");
        var tesla=AgentSpeedMonitor.Describe(new("child","root","","gpt-6-luna","Tesla"),partial);
        Check("child without task-start metadata retains an independent measured sample",Near(tesla.Tps,321000d/3120)&&tesla.Sample?.ResponseId=="tesla");
        Item(partial,"AgentMessage",7000,8000);Usage(partial,"foreign",9999,8010,thread:"foreign");
        Check("foreign replay usage cannot become this child's speed",partial.ResponseSpeeds.Sample?.ResponseId=="tesla");
        Usage(partial,"next-root",100,6200,root:"new-root");
        var afterRootChange=AgentSpeedMonitor.Describe(new("child","root","","gpt-6-luna","Tesla"),partial);
        Check("child root change preserves recent sample without reporting it as current",
            partial.ResponseSpeeds.Sample is null&&afterRootChange.Sample is null&&afterRootChange.RecentSample?.ResponseId=="tesla");
        Record(partial,"turn_context",new{model="gpt-6.1-sol"},9000);
        Check("model changes clear current and recent speed measured by the previous model",
            partial.DisplayTps is null&&partial.ResponseSpeeds.Sample is null&&partial.ResponseSpeeds.RecentSample is null);
        partial.ResponseSpeeds.Reset();
        Check("reader reset removes sample, linkage and modern-carrier state",partial.ResponseSpeeds.Sample is null
            &&partial.ResponseSpeeds.RootTurnId is null&&!partial.ResponseSpeeds.SawModernUsage);

        var running=new RolloutStreamState{ReaderSessionIdentity="child",Model="gpt-6-luna"};
        Start(running);Item(running,"Reasoning",1000,1153);
        Record(running,"response_item",new{type="function_call"},4000);
        Item(running,"CommandExecution",4000,60000); // tool duration must not become output time
        Usage(running,"tool-arguments",450,60010,reasoning:24);
        Check("running agent measures reasoning plus argument output without tool runtime",running.Streaming
            &&running.DisplayTps==150&&running.DisplayTpsHeld
            &&running.ResponseSpeeds.Sample is{ElapsedMs:3000,TimingBasis:"response-output-span"});
        Item(running,"Reasoning",61000,61500);
        Record(running,"response_item",new{type="custom_tool_call"},63000);
        Usage(running,"next-tool",200,63010,reasoning:50);
        Check("later tool response refreshes the independent running sample",running.DisplayTps==100
            &&running.ResponseSpeeds.Sample?.ResponseId=="next-tool");
        Record(running,"response_item",new{type="function_call"},64000);Usage(running,"no-start",900,64010);
        Check("tool-only response never invents its unobserved output start",running.DisplayTps==100
            &&running.ResponseSpeeds.Sample?.ResponseId=="next-tool");

        var directory=Path.Combine(Path.GetTempPath(),"CodexStatusbar-ResponseTail-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path=Path.Combine(directory,"child.jsonl");
            using(var writer=new StreamWriter(path))
            {
                writer.WriteLine(JsonSerializer.Serialize(new{type="session_meta",payload=new{id="child"}}));
                writer.WriteLine(new string(' ',TpsRules.TailReadBytes+1024));
                var rows=new RolloutStreamState();
                // Use the same production event format as the live reader without an observed task start.
                void Write(string type,object payload,int at)=>writer.WriteLine(JsonSerializer.Serialize(new{type,timestamp=Epoch.AddMilliseconds(at).ToString("o"),payload}));
                Write("token_usage_record",new{response_id="boundary",turn_id="turn",thread_id="child",root_turn_id="root-turn",usage=new{output_tokens=250}},2010);
                Write("event_msg",new{type="item_completed",turn_id="turn",item=new{type="AgentMessage"},started_at_ms=Ms(3000),completed_at_ms=Ms(4000)},4000);
                Write("token_usage_record",new{response_id="tail-valid",turn_id="turn",thread_id="child",root_turn_id="root-turn",
                    usage=new{output_tokens=120},thread_token_usage=new{input_tokens=100,output_tokens=370,total_tokens=470}},4010);
            }
            var reader=new RolloutReader(path);reader.Initialize();
            Check("bounded large-log read recovers per-response speed without full turn",reader.TailWindowBytes==TpsRules.TailReadBytes
                &&reader.State.DisplayTps==120&&reader.State.CurrentTurnStartedUtc is null);
            var monitor=new AgentSpeedMonitor(directory,()=>new[]{new AgentThreadRecord("child","root",path,"gpt-6-luna","Worker")});
            var rootSnapshot=new TokenSnapshot("root","",0,0,0,0,0,0,0,DateTime.UtcNow,TurnId:"root-turn",Source:"forced");
            Check("exact root-turn id recovers child linkage when parent start was outside tail",
                monitor.Apply(rootSnapshot).AgentSpeeds is[{ThreadId:"child",Tps:120}]);
            Check("other root turn cannot inherit a tail-recovered child sample",
                monitor.Apply(rootSnapshot with{TurnId="other-root-turn"}).AgentSpeeds is{Count:0});
        }
        finally{Directory.Delete(directory,true);}
        return checks;
    }
    private static bool Near(double? actual,double expected)=>actual is not null&&Math.Abs(actual.Value-expected)<.0001;
}
