using System.Text.Json;

namespace CodexStatusbar;

internal sealed record LocalSpeedSample(string ResponseId, string? TurnId, string? RootTurnId,
    string? Model, long OutputTokens, long ElapsedMs, DateTime MeasuredUtc,
    string TimingBasis = "model-item-union")
{
    public double Tps => OutputTokens * 1000d / ElapsedMs;
}

// Response throughput uses official output counts and the observed output span, including tool
// argument output. It is approximate, never advertised as decoder TPS; tool execution is excluded.
internal sealed class ResponseSpeedTracker
{
    private readonly List<(long Start,long End)> _windows = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private bool _boundary, _invalid, _message, _reasoning, _activity;
    private bool _calls;
    private long _lastOutputEnd;
    private long _boundaryMs;
    private string? _turn;
    private string? _model;
    public bool SawModernUsage { get; private set; }
    public string? RootTurnId { get; private set; }
    public LocalSpeedSample? Sample { get; private set; }
    public LocalSpeedSample? RecentSample { get; private set; }
    public bool Held => Sample is not null && (_activity || Sample.TimingBasis == "response-output-span");

    public void Reset()
    {
        Sample=null;RecentSample=null;RootTurnId=null;SawModernUsage=false;_turn=_model=null;_seen.Clear();
        ClearWindow(false,0);_activity=false;
    }
    private void ClearWindow(bool boundary,long at)
    { _windows.Clear();_invalid=_message=_reasoning=_calls=false;_lastOutputEnd=0;_boundary=boundary;_boundaryMs=at; }
    private static string? S(JsonElement p,string key)=>p.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    private static long L(JsonElement p,string key)=>p.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.Number&&v.TryGetInt64(out var n)?n:0;

    public void Observe(JsonElement root,string? identity,string? model)
    {
        if(!root.TryGetProperty("payload",out var p)||p.ValueKind!=JsonValueKind.Object)return;
        var kind=S(root,"type");var type=S(p,"type");
        var time=DateTimeOffset.TryParse(S(root,"timestamp"),out var parsed)?parsed:(DateTimeOffset?)null;
        if(model is not null)
        {
            if(_model is not null&&_model!=model){Sample=null;RecentSample=null;ClearWindow(false,0);}
            _model=model;
        }
        if(kind=="event_msg"&&type=="task_started")
        {
            var turn=S(p,"turn_id");
            if(_turn!=turn)
            {
                // A reused child's own subturn may advance inside one unchanged parent turn.
                // Exact root-turn filtering in the monitor prevents this aged sample crossing roots.
                var childSample=Sample is {RootTurnId:not null} s&&s.RootTurnId!=s.TurnId;
                if(!childSample)Sample=null;
                _turn=turn;_activity=childSample;ClearWindow(true,time?.ToUnixTimeMilliseconds()??0);
            }
            return;
        }
        if(kind=="response_item")
        {
            if(type?.EndsWith("_call",StringComparison.OrdinalIgnoreCase)==true)
            {
                _calls=true;_activity=true;
                // The output log has no first-token timestamp for a tool-only response. A preceding
                // timed reasoning/message item supplies the observed start; the call record supplies
                // the observed end, including parameter output. No tool completion time is used.
                if(_windows.Count==0||time is null)_invalid=true;
                else _lastOutputEnd=Math.Max(_lastOutputEnd,time.Value.ToUnixTimeMilliseconds());
            }
            return;
        }
        if(kind=="event_msg"&&type=="item_completed"&&p.TryGetProperty("item",out var item))
        {
            var itemType=S(item,"type");
            if(TpsRules.IsModelOutputItem(itemType))
            {
                var start=L(p,"started_at_ms");var end=L(p,"completed_at_ms");
                if(start<=0||TpsRules.NormalizeItemDuration(start,end)<=0||start<_boundaryMs)_invalid=true;
                else{_windows.Add((start,end));_lastOutputEnd=Math.Max(_lastOutputEnd,end);}
                _message|=itemType=="AgentMessage";_reasoning|=itemType=="Reasoning";_activity=true;
            }
            // Runtime of tools may overlap model output; it is neither added nor subtracted.
            return;
        }
        if(kind!="token_usage_record")return;
        var thread=S(p,"thread_id");
        if(identity is not null&&thread is not null&&identity!=thread)
        { ClearWindow(false,0);return; } // Never sample replayed parent/foreign usage in a child log.
        SawModernUsage=true;
        var id=S(p,"response_id");
        if(id is not null&&!_seen.Add(id))return;
        if(_seen.Count>4096){_seen.Clear();if(id is not null)_seen.Add(id);}
        var currentTurn=S(p,"turn_id");
        if(_turn is not null&&currentTurn is not null&&_turn!=currentTurn)
        {
            if(Sample is not {RootTurnId:not null} prior||prior.RootTurnId==prior.TurnId||prior.RootTurnId!=S(p,"root_turn_id"))Sample=null;
            _activity=true;ClearWindow(false,0);
        }
        _turn=currentTurn??_turn;
        var parentTurn=S(p,"root_turn_id");
        if(RootTurnId is not null&&parentTurn is not null&&RootTurnId!=parentTurn)
        {Sample=null;ClearWindow(false,0);}
        RootTurnId=parentTurn??RootTurnId;
        if(p.TryGetProperty("usage",out var usage)&&usage.ValueKind==JsonValueKind.Object)
        {
            var output=L(usage,"output_tokens");var reasoning=L(usage,"reasoning_output_tokens");
            var elapsed=_windows.Count==0?0:_lastOutputEnd-_windows.Min(w=>w.Start);
            // No sub-500ms spikes; reasoning-only output must account for every output token.
            var completeContent=(_calls||_message||_reasoning&&output==reasoning)
                &&reasoning<=output&&(reasoning<=0||_reasoning);
            if(_boundary&&!_invalid&&id is not null&&time is not null&&completeContent
                &&output>0&&elapsed>=500&&output*1000d/elapsed<=TpsRules.ImplausibleTps
                &&(Sample is null||time.Value.UtcDateTime>=Sample.MeasuredUtc))
            {
                Sample=new(id,_turn,RootTurnId,model,output,elapsed,time.Value.UtcDateTime,"response-output-span");
                RecentSample=Sample;
                _activity=false;
            }
            else if(Sample is not null)_activity=true;
        }
        ClearWindow(true,time?.ToUnixTimeMilliseconds()??0);
    }
    internal static long UnionMs(IEnumerable<(long Start,long End)> windows)
    {
        long total=0,start=0,end=0;
        foreach(var w in windows.OrderBy(w=>w.Start))
        {
            if(end==0){start=w.Start;end=w.End;}
            else if(w.Start<=end)end=Math.Max(end,w.End);
            else{total+=end-start;start=w.Start;end=w.End;}
        }
        return total+end-start;
    }
}
