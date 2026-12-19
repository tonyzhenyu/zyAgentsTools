using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SnapDev;

internal sealed record GitBaseline(string Head, Dictionary<string,string> Tracked);
internal sealed record Grant(string Root, string TaskId, string Principal, long Epoch, DateTimeOffset Expires,
    string[] Read, string[] Write, bool Paused = false, bool Exclusive = false, bool Metadata = false,
    bool Semantic = false, int Calls = 8, int Output = 6000, GitBaseline? Baseline = null);

internal sealed record SpanRef(string Path, string Revision, int Start, int End);
internal sealed record Receipt(string Fingerprint, string Path, string Before, string After, JsonObject? Result);
internal sealed record Page(string Query, int Offset);
internal sealed class Ledger
{
    public int Calls { get; set; }
    public int Output { get; set; }
    public Dictionary<string,Dictionary<string,string>> Snapshots { get; set; } = new();
    public Dictionary<string,SpanRef> Spans { get; set; } = new();
    public Dictionary<string,Page> Pages { get; set; } = new();
    public Dictionary<string,Receipt> Requests { get; set; } = new();
}

internal sealed class Session : IDisposable
{
    readonly string grantFile;
    readonly string stateFile;
    readonly FileStream gate;
    internal readonly Grant Policy;
    internal readonly string Key;
    internal readonly Ledger State;
    internal bool CanPatch => Policy.Write.Length > 0;

    internal Session()
    {
        Require(OperatingSystem.IsWindows(),"UNSUPPORTED_HOST");
        grantFile = Environment.GetEnvironmentVariable("SNAPDEV_GRANT") ?? throw new Fault("SCOPE_DENIED");
        Require(Path.IsPathFullyQualified(grantFile) && !grantFile.StartsWith(@"\\",StringComparison.Ordinal),"SCOPE_DENIED");
        try { Policy = Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new Fault("GRANT_UNAVAILABLE");
        }
        Require(Path.IsPathFullyQualified(Policy.Root) && !Policy.Root.StartsWith(@"\\",StringComparison.Ordinal)
            && Path.TrimEndingDirectorySeparator(Path.GetFullPath(Policy.Root)) == Policy.Root
            && Policy.Root.Length > 3 && !Path.GetFullPath(grantFile).StartsWith(Policy.Root + "\\",StringComparison.OrdinalIgnoreCase)
            && Policy.Read.Length is > 0 and <= 512 && Policy.Calls is > 0 and <= 100
            && Policy.Output is >= 512 and <= 200000 && Policy.Epoch > 0
            && !string.IsNullOrWhiteSpace(Policy.TaskId) && !string.IsNullOrWhiteSpace(Policy.Principal),"SCOPE_DENIED");
        Require(Policy.Read.Distinct(StringComparer.OrdinalIgnoreCase).Count()==Policy.Read.Length
            && Policy.Write.All(p=>Policy.Read.Contains(p) && Workspace.Writable(p)),"SCOPE_DENIED");
        foreach (string p in Policy.Read) Workspace.CheckName(p);
        if (Policy.Baseline is {} baseline)
            Require(Policy.Metadata && baseline.Tracked.All(pair=>Policy.Read.Contains(pair.Key)
                && pair.Value.Length==64 && pair.Value.All(Uri.IsHexDigit)),"SCOPE_DENIED");
        // The trusted host may mount the grant read-only and supply separate private
        // storage. Never accept a state directory from a tool request.
        string stateDir=Environment.GetEnvironmentVariable("SNAPDEV_STATE_DIR") ?? Path.GetDirectoryName(grantFile)!;
        Require(Path.IsPathFullyQualified(stateDir) && !stateDir.StartsWith(@"\\",StringComparison.Ordinal),"SCOPE_DENIED");
        stateDir=Path.TrimEndingDirectorySeparator(Path.GetFullPath(stateDir));
        for (var dir=new DirectoryInfo(stateDir);dir!=null;dir=dir.Parent)
            Require((dir.Attributes & FileAttributes.ReparsePoint)==0,"SCOPE_DENIED");
        var relative=Path.GetRelativePath(Policy.Root,stateDir);
        Require(Path.IsPathRooted(relative) || relative==".." || relative.StartsWith(@"..\",StringComparison.Ordinal)
            || relative.StartsWith(@".tools\",StringComparison.OrdinalIgnoreCase),"SCOPE_DENIED");
        Key = Id(Policy);
        stateFile = Path.Combine(stateDir,Key+".state");
        try { gate = new FileStream(stateFile+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
        catch (UnauthorizedAccessException) { throw new Fault("STATE_ACCESS_DENIED"); }
        catch (IOException) { throw new Fault("STATE_LOCK_UNAVAILABLE"); }
        try
        {
            State = File.Exists(stateFile)
                ? JsonSerializer.Deserialize<Ledger>(File.ReadAllBytes(stateFile),Options) ?? throw new Fault("UNAVAILABLE")
                : new Ledger();
        }
        catch { gate.Dispose(); throw; }
    }

    Grant Load()
    {
        var policy = JsonSerializer.Deserialize<Grant>(File.ReadAllBytes(grantFile),Options) ?? throw new Fault("SCOPE_DENIED");
        Require(!policy.Paused,"PAUSED");
        Require(policy.Expires > DateTimeOffset.UtcNow,"GRANT_EXPIRED");
        return policy;
    }

    internal void Current() => Require(Id(Load()) == Key,"GRANT_EXPIRED");
    internal void Save()
    {
        var pending = stateFile+".new";
        File.WriteAllBytes(pending,JsonSerializer.SerializeToUtf8Bytes(State,Options));
        File.Move(pending,stateFile,true);
    }
    public void Dispose() => gate.Dispose();
}

internal sealed class Workspace
{
    internal readonly SortedDictionary<string,Document> Files = new(StringComparer.Ordinal);
    internal readonly string Snapshot;
    internal readonly Session Session;
    internal readonly string? Branch;
    internal readonly string? Head;
    readonly string root;

    static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "AgentsTools","artifacts","worktree","bin","obj","node_modules","packages","cache",
        "logs","secrets","credentials","appsettings.json","launchSettings.json","target","dist",
        "secrets.json","credentials.json","id_rsa","auth.json","tokens.json"
    };

    internal static void CheckName(string name)
    {
        Require(name.Length is > 0 and <= 256 && !name.Contains('\\') && !Path.IsPathRooted(name),"SCOPE_DENIED");
        foreach (var part in name.Split('/'))
        {
            Require(part.Length > 0 && !part.StartsWith('.') && !part.EndsWith('.') && !part.EndsWith(' ')
                && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !part.Contains('~') && !Excluded.Contains(part)
                && !System.Text.RegularExpressions.Regex.IsMatch(part,@"(?i)^(con|prn|aux|nul|com\d|lpt\d)(\.|$)"),"SCOPE_DENIED");
        }
        Require(!Path.GetFileName(name).StartsWith("appsettings.",StringComparison.OrdinalIgnoreCase),"SCOPE_DENIED");
        Require(Path.GetExtension(name).ToLowerInvariant() is ".cs" or ".py" or ".xaml" or ".json" or ".md" or ".txt"
            or ".csproj" or ".xml" or ".hlsl" or ".props" or ".targets","SCOPE_DENIED");
    }

    internal static bool Writable(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is (".cs" or ".xaml" or ".hlsl" or ".py")
        && !System.Text.RegularExpressions.Regex.IsMatch(name,@"(?i)(^|/)(scripts?|tools?|packaging|verification|benchmarks?|tests?|testing)(/|$)|tests?\.|/test_|^test_|_test\.|\.g\.cs$");

    // Check every ancestor and the final opened handle. The host must own the
    // private grant directory and prevent replacement of workspace directories.
    static void Plain(string path) =>
        Require((File.GetAttributes(path) & FileAttributes.ReparsePoint)==0,"UNAVAILABLE");

    internal string Resolve(string path)
    {
        Require(Session.Policy.Read.Contains(path),"UNAVAILABLE");
        var full = root;
        foreach (var part in path.Split('/'))
        {
            full = Path.Combine(full,part);
            Plain(full);
        }
        return full;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInfoNative
    {
        public uint Attributes,CreationLow,CreationHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoNative info);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle handle,StringBuilder path,uint size,uint flags);

    internal FileStream Open(string path, bool writing=false)
    {
        var full = Resolve(path);
        var stream = File.Open(full,FileMode.Open,FileAccess.Read,writing ? FileShare.Read|FileShare.Delete : FileShare.Read);
        try
        {
            var resolved = new StringBuilder(4096);
            var len = GetFinalPathNameByHandle(stream.SafeFileHandle,resolved,4096,0);
            Require(len is > 0 and < 4096 && string.Equals(resolved.ToString(),@"\\?\"+full,StringComparison.OrdinalIgnoreCase)
                && GetFileInformationByHandle(stream.SafeFileHandle,out var info) && info.Links==1
                && (info.Attributes & 0x410)==0 && stream.Length <= 1_048_576,"UNAVAILABLE");
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    internal (string? Branch,string? Head) GitHead()
    {
        try
        {
            string git = Path.Combine(root,".git");
            Plain(git);
            string ReadRef(string name)
            {
                var f = Path.Combine(git,name);
                Plain(f);
                Require(new FileInfo(f).Length<=256,"UNAVAILABLE");
                return File.ReadAllText(f).Trim();
            }
            var head = ReadRef("HEAD");
            if (head!="ref: refs/heads/main") return (null,null);
            Plain(Path.Combine(git,"refs"));
            Plain(Path.Combine(git,"refs","heads"));
            string sha;
            try { sha = ReadRef("refs/heads/main"); }
            catch (FileNotFoundException) { return ("main",null); }
            return ("main",sha.Length is 40 or 64 && sha.All(Uri.IsHexDigit) ? sha : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Fault) { return (null,null); }
    }

    internal Workspace(Session s, Dictionary<string,Document> cache)
    {
        Session = s;
        root = s.Policy.Root;
        for (var dir = new DirectoryInfo(root); dir!=null; dir=dir.Parent) Plain(dir.FullName);
        if (s.Policy.Metadata || s.CanPatch) (Branch,Head) = GitHead();
        long total=0;
        foreach (var path in s.Policy.Read)
        {
            try
            {
                using var stream = Open(path);
                total += stream.Length;
                Require(total<=16*1024*1024,"RANGE_TOO_LARGE");
                var bytes=new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
                var rev=Hash(bytes);
                if (!cache.TryGetValue(path,out var doc) || doc.Revision!=rev)
                    cache[path]=doc=new Document(path,rev,bytes,s.Key);
                Files.Add(path,doc);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { cache.Remove(path); }
        }
        var versions=Files.ToDictionary(x=>x.Key,x=>x.Value.Revision);
        Snapshot=Id(s.Key,versions,s.Policy.Metadata ? Head ?? "" : "");
        s.State.Snapshots[Snapshot]=versions;
    }

    internal Document Get(string path) => Files.TryGetValue(path,out var d) ? d : throw new Fault("UNAVAILABLE");
    internal IEnumerable<Document> Scope(string scope) => Files.Values.Where(d=>scope=="" || d.Path==scope ||
        d.Path.StartsWith(scope+"/",StringComparison.Ordinal));
}
