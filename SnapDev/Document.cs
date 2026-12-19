using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace SnapDev;

internal sealed record Declaration(Document Doc, SyntaxNode Node, string Name, string Kind,
    string SymbolId, string Signature, int First, int Last)
{
    internal string Qualified => string.Join(".", Node.Ancestors().Reverse().Select(n=>n switch
    {
        BaseNamespaceDeclarationSyntax ns => ns.Name.ToString(),
        BaseTypeDeclarationSyntax t => t.Identifier.ValueText,
        _ => ""
    }).Where(s=>s.Length>0).Append(Name));

    internal JsonObject Describe() => Obj(new { path=Doc.Path, revision=Doc.Revision, symbolId=SymbolId,
        name=Name, qualified=Qualified, kind=Kind, signature=Signature, lines=new[]{First,Last} });
}

internal sealed class Document
{
    internal readonly string Path, Revision, Text;
    internal readonly bool Bom;
    internal readonly SourceText Source;
    internal readonly SyntaxTree? Tree;
    readonly Lazy<Declaration[]> declarations;
    internal Declaration[] Declarations => declarations.Value;
    internal string Line(int index) => Source.Lines[index-1].ToString();

    internal Document(string path,string revision,byte[] bytes,string key)
    {
        Path=path;
        Revision=revision;
        Bom=bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        Text=Utf8.GetString(bytes.AsSpan(Bom ? 3 : 0));
        Require(!Text.Contains('\0'),"UNAVAILABLE");
        Source=SourceText.From(Text,Utf8);
        if (path.EndsWith(".cs",StringComparison.OrdinalIgnoreCase))
            Tree=CSharpSyntaxTree.ParseText(Source,path:path);
        declarations=new(()=>Index(key).ToArray());
    }

    IEnumerable<Declaration> Index(string key)
    {
        if (Tree==null) yield break;
        foreach (var n in Tree.GetRoot().DescendantNodes(descendIntoChildren: x =>
            x is not (BlockSyntax or ExpressionSyntax or ArrowExpressionClauseSyntax)))
        {
            var (name,kind)=n switch
            {
                BaseTypeDeclarationSyntax t => (t.Identifier.ValueText,"type"),
                DelegateDeclarationSyntax d => (d.Identifier.ValueText,"type"),
                MethodDeclarationSyntax m => (m.Identifier.ValueText,"method"),
                ConstructorDeclarationSyntax c => (c.Identifier.ValueText,"method"),
                PropertyDeclarationSyntax p => (p.Identifier.ValueText,"property"),
                VariableDeclaratorSyntax v when v.Parent?.Parent is FieldDeclarationSyntax => (v.Identifier.ValueText,"field"),
                _ => ("","")
            };
            if (name=="") continue;
            SyntaxNode extent=n is VariableDeclaratorSyntax ? n.Parent!.Parent! : n;
            var lines=extent.GetLocation().GetLineSpan();
            var end=extent.ChildNodesAndTokens().FirstOrDefault(x=>x.IsKind(SyntaxKind.OpenBraceToken)
                || x.AsNode() is BlockSyntax or AccessorListSyntax or ArrowExpressionClauseSyntax).SpanStart;
            int length=Math.Min(200,(end>extent.SpanStart ? end : extent.Span.End)-extent.SpanStart);
            string sig=Text.Substring(extent.SpanStart,length).Replace('\n',' ').Replace('\r',' ').Trim();
            yield return new(this,n,name,kind,Id(key,Path,Revision,n.SpanStart,kind),sig,
                lines.StartLinePosition.Line+1,lines.EndLinePosition.Line+1);
        }
    }
}

internal sealed record Hit(string Path,int Line,string Relation,string Revision);

internal static class References
{
    internal static IEnumerable<Hit> Locate(Workspace ws,Declaration target,JsonObject args,Action partial)
    {
        var relation=args.S("relation","all");
        var docs=ws.Scope(args.S("scope"));
        if (args.S("accuracy")=="candidates")
        {
            Require(relation=="all");
            partial();
            foreach (var d in docs)
                foreach (var line in d.Source.Lines)
                    if (line.ToString().Contains(target.Name,StringComparison.Ordinal))
                        yield return new(d.Path,line.LineNumber+1,"unknown",d.Revision);
            yield break;
        }

        Require(ws.Session.Policy.Semantic,"SEMANTIC_UNAVAILABLE");
        // No project evaluation, external references, analyzers, generators or emit.
        var trees=ws.Files.Values.Select(d=>d.Tree).OfType<SyntaxTree>();
        var model=CSharpCompilation.Create("SnapDevScope",trees,
            new[]{MetadataReference.CreateFromFile(typeof(object).Assembly.Location)},
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var declaration=model.GetSemanticModel(target.Doc.Tree!).GetDeclaredSymbol(target.Node)
            ?? throw new Fault("SEMANTIC_UNAVAILABLE");
        // A source-only compilation cannot establish whole-program completeness.
        partial();
        foreach (var d in docs)
        {
            if (d.Tree==null) continue;
            var semantic=model.GetSemanticModel(d.Tree);
            foreach (var n in d.Tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (n.Identifier.ValueText!=target.Name) continue;
                var symbol=semantic.GetSymbolInfo(n).Symbol;
                if (symbol is IMethodSymbol { ReducedFrom: {} original }) symbol=original;
                if (!SymbolEqualityComparer.Default.Equals(symbol?.OriginalDefinition,declaration.OriginalDefinition)) continue;
                SyntaxNode expression=n.Parent is MemberAccessExpressionSyntax m && m.Name==n ? m : n;
                var op=expression.Parent switch
                {
                    InvocationExpressionSyntax i when i.Expression==expression => "calls",
                    AssignmentExpressionSyntax a when a.Left==expression => "writes",
                    PrefixUnaryExpressionSyntax p when p.OperatorToken.Text is "++" or "--" => "writes",
                    PostfixUnaryExpressionSyntax p when p.OperatorToken.Text is "++" or "--" => "writes",
                    ArgumentSyntax a when a.RefKindKeyword.Text is "out" or "ref" => "writes",
                    _ => "reads"
                };
                if (relation=="all" || relation==op)
                    yield return new(d.Path,n.GetLocation().GetLineSpan().StartLinePosition.Line+1,op,d.Revision);
            }
        }
    }
}
