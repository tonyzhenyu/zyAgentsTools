namespace SnapDev;

internal sealed class Engine
{
    readonly Dictionary<string,Document> cache = new();
    readonly Dictionary<string,Document> history = new();
    string? active;

    internal void Bind(Session session)
    {
        active ??= session.Key;
        Require(active==session.Key,"GRANT_EXPIRED");
    }

    internal JsonObject Call(Tool tool,JsonObject args)
    {
        using var session=new Session();
        Bind(session);
        var state=session.State;
        var grant=session.Policy;
        Require(state.Calls < grant.Calls && state.Output+128<=grant.Output,"BUDGET_EXHAUSTED");
        state.Calls++;
        session.Save();
        JsonObject result;
        try
        {
            Catalog.Validate(args,tool.Schema);
            Require(tool.Name!="code_patch" || session.CanPatch,"SCOPE_DENIED");
            var budget=Math.Min(args.N("maxTokens",tool.Budget),grant.Output-state.Output);
            Require(tool.Name!="code_patch" || budget>=tool.Budget,"BUDGET_EXHAUSTED");
            var workspace=new Workspace(session,cache);
            var call=new CallContext(workspace,args,budget,tool.Name,history);
            result=call.Execute(tool.Name);
            if (tool.Name!="code_patch" || args.S("mode")!="apply") session.Current();
            foreach (var d in workspace.Files.Values)
                history.TryAdd(Id(d.Path,d.Revision),d);
            // Bounded in-memory comparison data only. CLI calls retain version metadata.
            while (history.Count>1024 || history.Values.Sum(d=>(long)d.Text.Length)>24*1024*1024)
                history.Remove(history.Keys.First());
        }
        catch (Exception ex) { result=Failure(Code(ex)); }
        state.Output+=CallContext.Cost(result);
        try { session.Save(); }
        catch (IOException) when (tool.Name=="code_patch" && args.S("mode")=="apply")
        {
            return Failure("OUTCOME_UNKNOWN");
        }
        return result;
    }
}

internal sealed partial class CallContext
{
    readonly Workspace ws;
    readonly JsonObject a;
    readonly Ledger state;
    readonly string query;
    readonly int offset, budget;
    readonly Dictionary<string,Document> history;
    bool partialResult;

    internal CallContext(Workspace workspace,JsonObject args,int max,string name,Dictionary<string,Document> history)
    {
        ws=workspace;
        a=args;
        state=ws.Session.State;
        budget=max;
        this.history=history;
        var fields=args.Where(x=>x.Key!="cursor").OrderBy(x=>x.Key).ToDictionary(x=>x.Key,x=>x.Value);
        query=Id(workspace.Snapshot,name,fields);
        if (a.ContainsKey("cursor"))
        {
            if (!state.Pages.TryGetValue(a.S("cursor"),out var page) || page.Query!=query) throw new Fault("CURSOR_EXPIRED");
            offset=page.Offset;
        }
    }

    // Local estimate only. The host enforces model-specific token limits.
    internal static int Cost(JsonObject value) => (Utf8.GetByteCount(value.ToJsonString())+1)/2;

    JsonObject Envelope(JsonObject data,int? next=null,string? snapshot=null)
    {
        var meta=Obj(new { partial=partialResult,truncated=next.HasValue,estimatedTokens=0,
            callsLeft=ws.Session.Policy.Calls-state.Calls });
        if (next is int index) meta["nextCursor"]=Id(query,index);
        // Budget probes and the final response must own separate JSON trees.
        var output=new JsonObject { ["ok"]=true,["snapshot"]=snapshot??ws.Snapshot,["data"]=data.DeepClone(),["meta"]=meta };
        meta["estimatedTokens"]=Cost(output)+2;
        return output;
    }

    JsonObject Finish(JsonObject data,int? next=null)
    {
        var output=Envelope(data,next);
        Require(Cost(output)<=budget,"RANGE_TOO_LARGE");
        if (next is int index) state.Pages[Id(query,index)]=new(query,index);
        return output;
    }

    JsonObject PageOf(IEnumerable<JsonObject> items,int limit,JsonObject data)
    {
        var rows=items.Skip(offset).Take(limit+1).ToList();
        int count=Math.Min(limit,rows.Count);
        while (count>=0)
        {
            Require(count!=0 || rows.Count==0,"RANGE_TOO_LARGE");
            data["items"]=new JsonArray(rows.Take(count).Select(x=>x.DeepClone()).ToArray());
            int? next=count<rows.Count ? offset+count : null;
            if (Cost(Envelope(data,next))<=budget) return Finish(data,next);
            count--;
        }
        throw new Fault("RANGE_TOO_LARGE");
    }

    internal JsonObject Execute(string tool) => tool switch
    {
        "code_find"=>Find(), "code_read"=>Read(), "code_references"=>Refs(),
        "code_patch"=>Patch(), "project_changes"=>Changes(), "project_status"=>Status(),
        _=>throw new Fault("INVALID_ARGUMENT")
    };

    Declaration Symbol() => ws.Files.Values.SelectMany(d=>d.Declarations)
        .FirstOrDefault(d=>d.SymbolId==a.S("symbolId")) ?? throw new Fault("STALE_SYMBOL");

    JsonObject Find()
    {
        var docs=ws.Scope(a.S("scope"));
        var term=a.S("query");
        if (a.S("mode")=="literal")
        {
            Require(!a.ContainsKey("kind"));
            var hits=from d in docs from l in d.Source.Lines
                     let text=l.ToString() let pos=text.IndexOf(term,StringComparison.Ordinal)
                     where pos>=0
                     let start=Math.Max(0,pos-32)
                     select Obj(new { path=d.Path,revision=d.Revision,line=l.LineNumber+1,
                         excerpt=text.Substring(start,Math.Min(120,text.Length-start)) });
            return PageOf(hits,a.N("limit",8),Obj(new {resolution="literal"}));
        }

        var declarations=docs.SelectMany(d=>d.Declarations)
            .Where(d=>!a.ContainsKey("kind") || d.Kind==a.S("kind"))
            .Where(d=>d.Name.StartsWith(term,StringComparison.OrdinalIgnoreCase)
                || (term.Contains('.') && (d.Qualified.Equals(term,StringComparison.OrdinalIgnoreCase)
                    || d.Qualified.EndsWith("."+term,StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(d=>d.Qualified==term).ThenByDescending(d=>d.Name==term).Select(d=>d.Describe());
        return PageOf(declarations,a.N("limit",8),Obj(new {resolution="syntax"}));
    }

    JsonObject Read()
    {
        Require(a.ContainsKey("symbolId")!=a.ContainsKey("path"));
        var symbol=a.ContainsKey("symbolId") ? Symbol() : null;
        var d=symbol?.Doc??ws.Get(a.S("path"));
        var view=a.S("view",symbol==null ? "outline" : "body");
        Require((view is "body" or "signature")== (symbol!=null) && (view=="lines")==a.ContainsKey("range"));
        int first=symbol?.First??1,last=symbol?.Last??d.Source.Lines.Count;
        if (view=="lines")
        {
            first=a["range"]![0]!.GetValue<int>();
            last=a["range"]![1]!.GetValue<int>();
            Require(first<=last && last<=d.Source.Lines.Count);
        }
        if (view=="outline") Require(d.Tree!=null,"UNAVAILABLE");
        if (offset==0 && a.S("ifKnownRevision")==d.Revision)
            return Finish(Obj(new {unchanged=true,revision=d.Revision}));
        if (view=="signature") return Finish(symbol!.Describe());
        if (view=="outline")
        {
            return PageOf(d.Declarations.Select(x=>x.Describe()),a.N("maxLines",80),Obj(new {revision=d.Revision}));
        }
        first+=offset;
        Require(first<=last,"CURSOR_EXPIRED");
        int start=d.Source.Lines[first-1].Start;
        for (int endLine=Math.Min(last,first+a.N("maxLines",80)-1); endLine>=first; endLine--)
        {
            int end=d.Source.Lines[endLine-1].End;
            if (end-start>budget*2) continue;
            string spanId=Id(ws.Session.Key,d.Path,d.Revision,start,end);
            var data=Obj(new {path=d.Path,revision=d.Revision,lines=new[]{first,endLine},text=d.Text[start..end],spanId});
            int? next=endLine<last ? offset+endLine-first+1 : null;
            if (Cost(Envelope(data,next))>budget) continue;
            state.Spans[spanId]=new(d.Path,d.Revision,start,end);
            return Finish(data,next);
        }
        throw new Fault("RANGE_TOO_LARGE");
    }

    JsonObject Refs()
    {
        var target=Symbol();
        var hits=References.Locate(ws,target,a,()=>partialResult=true);
        var rows=a.S("groupBy")=="file"
            ? hits.GroupBy(h=>h.Path).Select(g=>Obj(new {path=g.Key,revision=g.First().Revision,count=g.Count()}))
            : hits.Select(h=>Obj(h));
        return PageOf(rows,a.N("limit",12),Obj(new {resolution=a.S("accuracy")=="candidates"?"literal":"semantic",
            coverage="assigned-source-only"}));
    }

    JsonObject Status()
    {
        var docs=ws.Scope(a.S("scope")).ToArray();
        var permission=ws.Session.Policy;
        var data=Obj(new {vcs=permission.Metadata && ws.Branch!=null?"git":"unavailable",state="active",
            scope="assigned",files=docs.Length,index="on-demand",
            writeMode=!ws.Session.CanPatch?"read-only":permission.Exclusive && ws.Branch=="main"?"apply":"preview",
            modified=(int?)null,untracked=(int?)null,conflicts=(int?)null});
        if (permission.Metadata)
        {
            data["branch"]=ws.Branch;
            data["head"]=ws.Head;
            if (permission.Baseline is {} baseline && ws.Head!=null && baseline.Head==ws.Head)
            {
                var scope=a.S("scope");
                data["modified"]=baseline.Tracked.Count(pair=>
                    (scope=="" || pair.Key==scope || pair.Key.StartsWith(scope+"/",StringComparison.Ordinal)) &&
                    (!ws.Files.TryGetValue(pair.Key,out var file) ||
                     !pair.Value.Equals(file.Revision,StringComparison.OrdinalIgnoreCase)));
                data["untracked"]=docs.Count(d=>!baseline.Tracked.ContainsKey(d.Path));
            }
        }
        // Never claim a clean index from HEAD metadata alone.
        partialResult=true;
        if (!a.ContainsKey("includePaths") || !a["includePaths"]!.GetValue<bool>()) return Finish(data);
        return PageOf(docs.Select(d=>Obj(new {path=d.Path,revision=d.Revision})),a.N("limit",8),data);
    }

    JsonObject Changes()
    {
        if (!state.Snapshots.TryGetValue(a.S("since"),out var before)) throw new Fault("BASELINE_EXPIRED");
        var detail=a.S("detail","files");
        Require(detail=="hunks" || !a.ContainsKey("contextLines"));
        var paths=a["paths"]?.AsArray().Select(n=>n!.GetValue<string>()).ToHashSet();
        IEnumerable<JsonObject> Rows()
        {
            foreach (var path in ws.Session.Policy.Read.Order(StringComparer.Ordinal))
            {
                if (paths!=null && !paths.Contains(path)) continue;
                before.TryGetValue(path,out var old);
                ws.Files.TryGetValue(path,out var doc);
                if (old==doc?.Revision) continue;
                bool ours=state.Requests.Values.Any(r=>r.Result!=null && r.Path==path && r.Before==old && r.After==doc?.Revision);
                var row=Obj(new {path,before=old,after=doc?.Revision,change=old==null?"added":doc==null?"deleted":"modified",
                    origin=ours?"recorded-tool-write":"unknown"});
                if (detail!="files")
                {
                    if (old==null || doc==null || !history.TryGetValue(Id(path,old),out var prior))
                        partialResult=true;
                    else DescribeDelta(row,prior,doc,detail);
                }
                yield return row;
            }
        }
        return PageOf(Rows(),Math.Min(a.N("limit",10),detail=="hunks"?3:20),Obj(new {from=a.S("since"),to=ws.Snapshot}));
    }

    void DescribeDelta(JsonObject row,Document prior,Document doc,string detail)
    {
        int start=0,b=prior.Source.Lines.Count,c=doc.Source.Lines.Count;
        while(start<Math.Min(b,c) && prior.Line(start+1)==doc.Line(start+1)) start++;
        while(b>start && c>start && prior.Line(b)==doc.Line(c)) { b--; c--; }
        if (detail=="symbols")
        {
            partialResult=true;
            var names=prior.Declarations.Where(x=>x.Last>start && x.First<=b)
                .Concat(doc.Declarations.Where(x=>x.Last>start && x.First<=c)).Select(x=>x.Name).Distinct().Take(8);
            row["overlappingSymbols"]=JsonSerializer.SerializeToNode(names.ToArray());
            return;
        }
        int ctx=a.N("contextLines",1);
        int first=Math.Max(0,start-ctx),end=Math.Min(doc.Source.Lines.Count,c+ctx);
        row["removedLines"]=b-start;
        row["insertedLines"]=c-start;
        row["startLine"]=first+1;
        if (end-first>40) { partialResult=true; return; }
        var text=string.Join("\n",Enumerable.Range(first,end-first).Select(i=>doc.Line(i+1)));
        if (Utf8.GetByteCount(text)<budget) row["currentText"]=text;
        else partialResult=true;
    }
}
