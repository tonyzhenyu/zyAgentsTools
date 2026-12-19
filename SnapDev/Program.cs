namespace SnapDev;

internal static class Program
{
    static readonly Engine Core=new();

    static int Main(string[] args)
    {
        Console.InputEncoding=Utf8;
        Console.OutputEncoding=Utf8;
        if (args is ["mcp"]) return Serve();
        if (args is [] or ["--help"])
        {
            Console.WriteLine("snapdev mcp | snapdev <find|read|refs|patch|changes|status> [--json-in -] [--json]");
            foreach (var t in Catalog.Tools) Console.WriteLine($"{t.Cli,-10} {t.Description}");
            return 0;
        }
        JsonObject result;
        try
        {
            var tool=Catalog.Tools.FirstOrDefault(t=>t.Cli==args[0]) ?? throw new Fault("INVALID_ARGUMENT");
            Require(args[1..] is [] or ["--json"] or ["--json-in","-"] or ["--json-in","-","--json"]);
            Require(Console.IsInputRedirected || tool.Cli=="status");
            string body=Console.IsInputRedirected ? Input(false)??"{}" : "{}";
            result=Core.Call(tool,Parse(body));
        }
        catch (Exception e) { result=Failure(Code(e)); }
        Console.WriteLine(result.ToJsonString());
        if (result["ok"]!.GetValue<bool>()) return 0;
        return result["error"]!.AsObject().S("code") switch
        {
            "INVALID_ARGUMENT" or "OVERLAPPING_EDITS" or "NO_CHANGE" => 2,
            "SCOPE_DENIED" or "PAUSED" or "GRANT_EXPIRED" or "WHOLE_FILE_DENIED" => 3,
            "CURSOR_EXPIRED" or "BASELINE_EXPIRED" or "REQUEST_ID_REUSED" or "REVISION_CONFLICT" or "STALE_SYMBOL" or "OUTCOME_UNKNOWN" => 4,
            "WRITE_GUARD_UNAVAILABLE" or "BUDGET_EXHAUSTED" or "SEMANTIC_UNAVAILABLE" or "RANGE_TOO_LARGE" or "UNAVAILABLE"
                or "GRANT_UNAVAILABLE" or "STATE_ACCESS_DENIED" or "STATE_LOCK_UNAVAILABLE" => 5,
            _=>6
        };
    }

    static JsonObject Parse(string value)
    {
        using var json=JsonDocument.Parse(value,new JsonDocumentOptions { MaxDepth=24,AllowDuplicateProperties=false });
        return JsonNode.Parse(json.RootElement.GetRawText())!.AsObject();
    }

    static string? Input(bool line)
    {
        var buffer=new StringBuilder();
        int ch;
        while ((ch=Console.In.Read())!=-1)
        {
            if (line && ch=='\n') break;
            Require(buffer.Length<131072,"RANGE_TOO_LARGE");
            buffer.Append((char)ch);
        }
        return ch<0 && buffer.Length==0 ? null : buffer.ToString();
    }

    static object Describe(Tool tool) => new
    {
        name=tool.Name,description=tool.Description,inputSchema=tool.Schema,
        outputSchema=new
        {
            type="object",required=new[]{"ok"},
            properties=new {ok=new {type="boolean"},snapshot=new {type="string"},data=new {type="object"},
                meta=new {type="object"},error=new {type="object"}}
        },
        annotations=new { readOnlyHint=tool.Name!="code_patch",openWorldHint=false }
    };

    static object Invoke(JsonObject p)
    {
        JsonObject result;
        try
        {
            var tool=Catalog.Tools.FirstOrDefault(t=>t.Name==p.S("name")) ?? throw new Fault("INVALID_ARGUMENT");
            result=Core.Call(tool,p["arguments"]?.AsObject()??new JsonObject());
        }
        catch (Exception ex) { result=Failure(Code(ex)); }
        return new {isError=!result["ok"]!.GetValue<bool>(),structuredContent=result,
            content=new[]{new {type="text",text=result.ToJsonString()}}};
    }

    static int Serve()
    {
        bool started=false,ready=false;
        while (true)
        {
            JsonNode? id=null;
            bool notification=false;
            try
            {
                var line=Input(true);
                if (line==null) return 0;
                var request=Parse(line);
                id=request["id"];
                string method=request.S("method");
                if (request.S("jsonrpc")!="2.0" || method=="" ||
                    (id!=null && id.GetValueKind() is not (JsonValueKind.Number or JsonValueKind.String)))
                {
                    RpcError(null,-32600,"Invalid request");
                    continue;
                }
                notification=!request.ContainsKey("id");
                if (notification)
                {
                    if (started && method=="notifications/initialized") ready=true;
                    continue;
                }
                if (id==null) { RpcError(null,-32600,"Invalid request"); continue; }
                var p=request["params"]?.AsObject()??new JsonObject();
                object response;
                switch (method)
                {
                    case "initialize" when !started:
                        using (var binding=new Session()) Core.Bind(binding);
                        var version=p.S("protocolVersion");
                        response=new
                        {
                            protocolVersion=version is "2025-06-18" or "2025-11-25" ? version : "2025-11-25",
                            capabilities=new {tools=new {listChanged=false}},
                            serverInfo=new {name="snapdev",version="0.1.0"}
                        };
                        started=true;
                        break;
                    case "ping": response=new JsonObject(); break;
                    case "tools/list" when ready:
                        using (var session=new Session())
                        {
                            Core.Bind(session);
                            response=new {tools=Catalog.Tools.Where(t=>t.Name!="code_patch" || session.CanPatch).Select(Describe).ToArray()};
                        }
                        break;
                    case "tools/call" when ready:
                        response=Invoke(p);
                        break;
                    default: RpcError(id,-32601,"Method unavailable"); continue;
                }
                Console.WriteLine(JsonSerializer.Serialize(new {jsonrpc="2.0",id,result=response},Options));
            }
            catch (Fault e) when (e.Message=="RANGE_TOO_LARGE")
            {
                RpcError(null,-32600,"Frame too large");
                return 2;
            }
            catch (JsonException) { RpcError(null,-32700,"Parse error"); }
            catch (Exception e)
            {
                if (!notification) RpcError(id,-32602,Code(e));
            }
        }
    }

    static void RpcError(JsonNode? id,int code,string message) =>
        Console.WriteLine(JsonSerializer.Serialize(new {jsonrpc="2.0",id,error=new {code,message}},Options));
}
