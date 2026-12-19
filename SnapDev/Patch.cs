namespace SnapDev;

internal sealed partial class CallContext
{
    sealed record Change(int Start,int End,string Text);

    JsonObject Patch()
    {
        var session=ws.Session;
        var grant=session.Policy;
        var path=a.S("path");
        Require(grant.Write.Contains(path),"SCOPE_DENIED");
        bool apply=a.S("mode")=="apply";
        string request=a.S("requestId"), fingerprint=Id(a);
        Require(!apply || request.Length>0);
        if (apply && state.Requests.TryGetValue(request,out var receipt))
        {
            Require(receipt.Fingerprint==fingerprint,"REQUEST_ID_REUSED");
            if (receipt.Result==null) throw new Fault("OUTCOME_UNKNOWN");
            return Finish(receipt.Result);
        }

        var d=ws.Get(path);
        Require(a.S("expectedRevision")==d.Revision,"REVISION_CONFLICT");
        var edits=new List<Change>();
        int inputBytes=0,added=0,removed=0;
        string remainder=d.Text.Replace("\r\n","");
        Require(!remainder.Contains('\r') && !(d.Text.Contains("\r\n") && remainder.Contains('\n')),"UNSUPPORTED_ENCODING");
        var newline=d.Text.Contains("\r\n")?"\r\n":"\n";
        foreach (var item in a["edits"]!.AsArray())
        {
            var edit=item!.AsObject();
            if (!state.Spans.TryGetValue(edit.S("spanId"),out var span) ||
                span.Path!=path || span.Revision!=d.Revision) throw new Fault("REVISION_CONFLICT");
            string text=edit.S("text");
            inputBytes+=Utf8.GetByteCount(text);
            Require(inputBytes<=16384,"RANGE_TOO_LARGE");
            text=text.Replace("\r\n","\n");
            Require(!text.Contains('\r'));
            text=text.Replace("\n",newline);
            int start=span.Start,end=span.End;
            switch (edit.S("op"))
            {
                case "insertBefore": end=start; break;
                case "insertAfter": start=end; break;
                case "replace":
                    Require(start>0 || end<d.Text.TrimEnd('\r','\n').Length,"WHOLE_FILE_DENIED");
                    break;
            }
            Require(edits.All(e=>end<e.Start || start>e.End),"OVERLAPPING_EDITS");
            Require(start!=end || text.Length!=0);
            added+=text.Length==0?0:text.Count(x=>x=='\n')+1;
            removed+=end==start?0:d.Text[start..end].Count(x=>x=='\n')+1;
            edits.Add(new(start,end,text));
        }

        var builder=new StringBuilder(d.Text);
        foreach (var e in edits.OrderByDescending(e=>e.Start))
            builder.Remove(e.Start,e.End-e.Start).Insert(e.Start,e.Text);
        var bytes=Utf8.GetBytes(builder.ToString());
        if (d.Bom) bytes=[..Encoding.UTF8.Preamble,..bytes];
        Require(bytes.Length<=1_048_576,"RANGE_TOO_LARGE");
        var after=Hash(bytes);
        Require(after!=d.Revision,"NO_CHANGE");
        var data=Obj(new {applied=apply,path,before=d.Revision,added,removed});
        data[apply?"after":"proposedRevision"]=after;
        if (!apply) return Finish(data);

        Require(grant.Exclusive && ws.Branch=="main","WRITE_GUARD_UNAVAILABLE");
        var versions=new Dictionary<string,string>(state.Snapshots[ws.Snapshot]) { [path]=after };
        string next=Id(session.Key,versions,grant.Metadata ? ws.Head??"" : "");
        var reply=Envelope(data,null,next);
        Require(Cost(reply)<=budget,"RANGE_TOO_LARGE");

        // Persist intent before replacement. An interrupted operation must never replay blindly.
        state.Requests[request]=new(fingerprint,path,d.Revision,after,null);
        session.Save();
        try
        {
            Commit(session,d,bytes);
        }
        catch (Fault)
        {
            state.Requests.Remove(request);
            throw;
        }
        catch (IOException) { throw new Fault("OUTCOME_UNKNOWN"); }
        state.Snapshots[next]=versions;
        state.Requests[request]=new(fingerprint,path,d.Revision,after,data);
        try { session.Save(); }
        catch (IOException) { throw new Fault("OUTCOME_UNKNOWN"); }
        return reply;
    }

    void Commit(Session session,Document doc,byte[] bytes)
    {
        string target=ws.Resolve(doc.Path);
        string pending=Path.Combine(Path.GetDirectoryName(target)!,".snapdev-"+Guid.NewGuid().ToString("N"));
        bool created=false;
        try
        {
            using (var output=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created=true;
                output.Write(bytes);
                output.Flush(true);
            }
            // An external exclusive writer lease is mandatory. FileShare alone
            // cannot prevent another actor from renaming a directory or file.
            using var input=ws.Open(doc.Path,true);
            Require(Convert.ToHexStringLower(SHA256.HashData(input))==doc.Revision,"REVISION_CONFLICT");
            Require(ws.GitHead()==(ws.Branch,ws.Head),"REVISION_CONFLICT");
            session.Current();
            File.Replace(pending,target,null);
            created=false;
        }
        finally
        {
            if (created) File.Delete(pending);
        }
    }
}
