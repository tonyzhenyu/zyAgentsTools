global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Security.Cryptography;
global using static SnapDev.Wire;

namespace SnapDev;

internal sealed class Fault(string code) : Exception(code) { }

internal static class Wire
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    internal static JsonObject Obj(object value) => JsonSerializer.SerializeToNode(value, Options)!.AsObject();
    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal static string Id(params object[] parts) => Hash(JsonSerializer.SerializeToUtf8Bytes(parts, Options))[..32];
    internal static string S(this JsonObject a, string key, string fallback = "") => a[key]?.GetValue<string>() ?? fallback;
    internal static int N(this JsonObject a, string key, int fallback) => a[key]?.GetValue<int>() ?? fallback;
    internal static void Require(bool ok, string code = "INVALID_ARGUMENT")
    {
        if (!ok) throw new Fault(code);
    }

    internal static string Code(Exception e) => e switch
    {
        Fault => e.Message,
        JsonException or InvalidOperationException or ArgumentException or FormatException or OverflowException => "INVALID_ARGUMENT",
        IOException or UnauthorizedAccessException => "UNAVAILABLE",
        _ => "INTERNAL_ERROR"
    };

    internal static JsonObject Failure(string code) => Obj(new
    {
        ok = false,
        error = new { code, retryable = false, next = code switch
        {
            "REVISION_CONFLICT" or "OUTCOME_UNKNOWN" => "Stop writes and review the current changes.",
            "BUDGET_EXHAUSTED" or "GRANT_EXPIRED" or "PAUSED" => "Stop and return control to the host.",
            "SEMANTIC_UNAVAILABLE" => "Request candidates explicitly if approximate results suffice.",
            "WRITE_GUARD_UNAVAILABLE" => "Request preview only.",
            "RANGE_TOO_LARGE" => "Select a smaller complete range.",
            _ => "Review the request and scope before proceeding."
        }}
    });
}

internal sealed record Tool(string Name, string Cli, string Description, int Budget, JsonObject Schema);

internal static class Catalog
{
    static JsonObject Str(int max = 256) => Obj(new { type = "string", minLength = 1, maxLength = max });
    static JsonObject Num(int high, int low = 1) => Obj(new { type = "integer", minimum = low, maximum = high });
    static JsonObject Choice(params string[] values) => Obj(new { type = "string", @enum = values });
    static JsonObject ListOf(JsonObject items, int high, int low = 1) =>
        Obj(new { type = "array", items, minItems = low, maxItems = high });
    static JsonObject Fields(object fields, params string[] required) =>
        Obj(new { type = "object", properties = fields, additionalProperties = false, required });

    static Tool Query(string name, string cli, string desc, int budget, object fields, params string[] required)
    {
        var schema = Fields(fields, required);
        var props = schema["properties"]!.AsObject();
        props["cursor"] = Str(64);
        props["maxTokens"] = Num(2000,128);
        return new(name, cli, desc, budget, schema);
    }

    internal static readonly Tool[] Tools =
    [
        Query("code_find","find","Locate C# declarations or literal text within the grant.",400,
            new { query=Str(128), mode=Choice("symbol","literal"), scope=Str(), kind=Choice("type","method","property","field"), limit=Num(20) },"query"),
        Query("code_read","read","Read one symbol or path. Lines are 1-based inclusive.",1200,
            new { symbolId=Str(), path=Str(), view=Choice("signature","body","outline","lines"),
                range=ListOf(Num(int.MaxValue),2,2), ifKnownRevision=Str(), maxLines=Num(100) }),
        Query("code_references","refs","Resolve C# references or return explicitly requested candidates.",600,
            new { symbolId=Str(), relation=Choice("all","calls","reads","writes"), scope=Str(),
                accuracy=Choice("semantic","candidates"), groupBy=Choice("location","file"), limit=Num(30) },"symbolId"),
        new("code_patch","patch","Preview or conditionally apply edits to one authorized file.",300,
            Fields(new { path=Str(), expectedRevision=Str(), mode=Choice("preview","apply"), requestId=Str(128),
                edits=ListOf(Fields(new { spanId=Str(), op=Choice("replace","insertBefore","insertAfter"),
                    text=Obj(new { type="string",maxLength=16384 }) },"spanId","op","text"),8) },
                "path","expectedRevision","edits")),
        Query("project_changes","changes","Compare scoped files with a previous snapshot.",700,
            new { since=Str(), paths=ListOf(Str(),8), detail=Choice("files","symbols","hunks"), limit=Num(20), contextLines=Num(3,0) },"since"),
        Query("project_status","status","Get the current scoped snapshot and write mode.",250,
            new { scope=Str(), includePaths=Obj(new { type="boolean" }), limit=Num(20) })
    ];

    // The same closed schema drives discovery and both transports.
    internal static void Validate(JsonNode? value, JsonNode schema)
    {
        if (value is null) throw new Fault("INVALID_ARGUMENT");
        switch (schema["type"]!.GetValue<string>())
        {
            case "object":
                var fields = schema["properties"]!.AsObject();
                var obj = value.AsObject();
                foreach (var k in schema["required"]!.AsArray()) Require(obj.ContainsKey(k!.GetValue<string>()));
                foreach (var (key,item) in obj)
                {
                    Require(fields.ContainsKey(key));
                    Validate(item,fields[key]!);
                }
                break;
            case "array":
                var array = value.AsArray();
                Require(array.Count >= schema["minItems"]!.GetValue<int>() && array.Count <= schema["maxItems"]!.GetValue<int>());
                foreach (var item in array) Validate(item,schema["items"]!);
                break;
            case "string":
                var s = value.GetValue<string>();
                Require(!s.Contains('\0'));
                if (schema["enum"] is JsonArray allowed) Require(allowed.Any(v => v!.GetValue<string>() == s));
                else Require(s.Length >= schema.AsObject().N("minLength",0) && Utf8.GetByteCount(s) <= schema["maxLength"]!.GetValue<int>());
                break;
            case "integer":
                int n = value.GetValue<int>();
                Require(n >= schema["minimum"]!.GetValue<int>() && n <= schema["maximum"]!.GetValue<int>());
                break;
            case "boolean": _ = value.GetValue<bool>(); break;
            default: throw new Fault("INVALID_ARGUMENT");
        }
    }
}
