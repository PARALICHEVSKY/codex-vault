using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexAccounts;

internal sealed record CodexThread(string Id,string Title,string Cwd,DateTimeOffset UpdatedAt,string RolloutPath);

// Read-only access to Codex Desktop's local state: the list of chats for the chat picker
// and the route of the chat that is currently open. Uses the SQLite library that ships
// with Windows (winsqlite3.dll), so no extra dependency is needed. Nothing here writes
// to Codex files.
internal static class CodexState
{
    private const int OpenReadOnly=1,OpenReadWrite=2,OpenCreate=4;
    private static readonly IntPtr Transient=new(-1);
    private static readonly Regex GuidInText=new(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",RegexOptions.Compiled);

    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(byte[] filename,out IntPtr db,int flags,IntPtr vfs);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_busy_timeout(IntPtr db,int milliseconds);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db,byte[] sql,int bytes,out IntPtr statement,IntPtr tail);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr statement);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_text(IntPtr statement,int index,byte[] value,int bytes,IntPtr destructor);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr statement,int column);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(IntPtr statement,int column);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_column_count(IntPtr statement);

    private static byte[] Utf8z(string value)
    {
        var bytes=Encoding.UTF8.GetBytes(value);
        var result=new byte[bytes.Length+1];
        bytes.CopyTo(result,0);
        return result;
    }

    private static string ColumnText(IntPtr statement,int column)
    {
        var pointer=sqlite3_column_text(statement,column);
        if(pointer==IntPtr.Zero)return "";
        int length=sqlite3_column_bytes(statement,column);
        return length<=0?"":Marshal.PtrToStringUTF8(pointer,length)??"";
    }

    private static IntPtr Open(string path,int flags)
    {
        if(sqlite3_open_v2(Utf8z(path),out var db,flags,IntPtr.Zero)!=0)
        {
            if(db!=IntPtr.Zero)sqlite3_close_v2(db);
            throw new IOException("Не удалось открыть локальную базу Codex.");
        }
        sqlite3_busy_timeout(db,1500);
        return db;
    }

    internal static List<string[]> Query(string path,string sql,params string[] args)
    {
        var rows=new List<string[]>();
        IntPtr db=IntPtr.Zero,statement=IntPtr.Zero;
        try
        {
            if(!File.Exists(path))return rows;
            db=Open(path,OpenReadOnly);
            if(sqlite3_prepare_v2(db,Utf8z(sql),-1,out statement,IntPtr.Zero)!=0)return rows;
            for(int i=0;i<args.Length;i++)
                sqlite3_bind_text(statement,i+1,Utf8z(args[i]),-1,Transient);
            int columns=sqlite3_column_count(statement);
            while(sqlite3_step(statement)==100)
            {
                var row=new string[columns];
                for(int c=0;c<columns;c++)row[c]=ColumnText(statement,c);
                rows.Add(row);
            }
        }
        catch(Exception ex) when(ex is IOException or DllNotFoundException or EntryPointNotFoundException){}
        finally
        {
            if(statement!=IntPtr.Zero)sqlite3_finalize(statement);
            if(db!=IntPtr.Zero)sqlite3_close_v2(db);
        }
        return rows;
    }

    internal static bool Execute(string path,string sql,params string[] args)
    {
        IntPtr db=IntPtr.Zero,statement=IntPtr.Zero;
        try
        {
            db=Open(path,OpenReadWrite|OpenCreate);
            if(sqlite3_prepare_v2(db,Utf8z(sql),-1,out statement,IntPtr.Zero)!=0)return false;
            for(int i=0;i<args.Length;i++)
                sqlite3_bind_text(statement,i+1,Utf8z(args[i]),-1,Transient);
            return sqlite3_step(statement)==101;
        }
        catch(Exception ex) when(ex is IOException or DllNotFoundException or EntryPointNotFoundException){return false;}
        finally
        {
            if(statement!=IntPtr.Zero)sqlite3_finalize(statement);
            if(db!=IntPtr.Zero)sqlite3_close_v2(db);
        }
    }

    private const string ThreadColumns=
        "select id, trim(replace(replace(coalesce(nullif(trim(name),''),nullif(trim(title),''),'Без названия'),char(10),' '),char(13),' ')), "+
        "trim(coalesce(cwd,'')), cast(coalesce(updated_at_ms,updated_at*1000,0) as text), coalesce(rollout_path,'') from threads ";

    internal static IReadOnlyList<CodexThread> ReadThreads(string home,int limit=80)
    {
        var path=Path.Combine(home,"state_5.sqlite");
        var rows=Query(path,ThreadColumns+
            "where coalesce(archived,0)=0 and coalesce(agent_path,'')='' order by coalesce(updated_at_ms,updated_at*1000,0) desc limit "+Math.Clamp(limit,1,200));
        if(rows.Count==0)
            rows=Query(path,ThreadColumns+
                "where coalesce(archived,0)=0 order by coalesce(updated_at_ms,updated_at*1000,0) desc limit "+Math.Clamp(limit,1,200));
        var result=new List<CodexThread>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var row in rows)
        {
            if(row.Length<5 || !Guid.TryParse(row[0],out _))continue;
            var id=row[0].Trim();
            if(!seen.Add(id))continue;
            long.TryParse(row[3],NumberStyles.Integer,CultureInfo.InvariantCulture,out long stamp);
            var updated=stamp>0?DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(stamp,253402300799000L)).ToLocalTime():DateTimeOffset.MinValue;
            var title=CleanTitle(row[1]);
            var cwd=CleanPath(row[2]);
            var rollout=CleanPath(row[4]);
            result.Add(new CodexThread(id,title,cwd,updated,rollout));
        }
        return result;
    }

    internal static CodexThread? FindThread(string home,string threadId)
    {
        if(!Guid.TryParse(threadId,out _))return null;
        var path=Path.Combine(home,"state_5.sqlite");
        var rows=Query(path,ThreadColumns+"where id=?1 and coalesce(archived,0)=0 limit 1",threadId.Trim());
        if(rows.Count==0)return null;
        var row=rows[0];
        if(row.Length<5)return null;
        long.TryParse(row[3],NumberStyles.Integer,CultureInfo.InvariantCulture,out long stamp);
        var updated=stamp>0?DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(stamp,253402300799000L)).ToLocalTime():DateTimeOffset.MinValue;
        return new CodexThread(row[0].Trim(),CleanTitle(row[1]),CleanPath(row[2]),updated,CleanPath(row[4]));
    }

    // The chat route stored by Codex Desktop for the active account, e.g.
    // {"route":"/local/<thread-id>","row":{...}} or "/local/<thread-id>".
    internal static string? ThreadIdFromRoute(string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return null;
        string text=raw.Trim();
        try
        {
            if(text.StartsWith('"'))
            {
                using var doc=JsonDocument.Parse(text);
                text=doc.RootElement.ValueKind==JsonValueKind.String?doc.RootElement.GetString()??"":"";
            }
            else if(text.StartsWith('{'))
            {
                using var doc=JsonDocument.Parse(text);
                text=doc.RootElement.TryGetProperty("route",out var route) && route.ValueKind==JsonValueKind.String
                    ?route.GetString()??"":"";
            }
        }
        catch(JsonException){return null;}
        var match=GuidInText.Match(text);
        return match.Success?match.Value.ToLowerInvariant():null;
    }

    // Chat that was open in Codex for the given account (falls back to the last chat for
    // the owner scope when the account cannot be matched).
    internal static string? LastActiveThread(string home,string? accountId)
    {
        var path=Path.Combine(home,".codex-global-state.sqlite");
        if(!File.Exists(path))return null;
        string? route=null;
        if(!string.IsNullOrWhiteSpace(accountId))
        {
            var scopes=Query(path,
                "select scope from settings where scope like 'electron-owner-atoms:%' and "+
                "((key='sidebar-mcp-destination-discovery-by-account-id-v1' and instr(value,?1)>0) or key='account-section-import-owner:'||?1) limit 1",
                accountId);
            if(scopes.Count>0)
            {
                var values=Query(path,"select value from settings where scope=?1 and key='desktop-last-route-v1' limit 1",scopes[0][0]);
                if(values.Count>0)route=values[0][0];
            }
        }
        if(route==null)
        {
            var values=Query(path,"select value from settings where key='desktop-last-route-v1' limit 1");
            if(values.Count>0)route=values[0][0];
        }
        return ThreadIdFromRoute(route);
    }

    internal static string CleanPath(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return "";
        var text=value.Trim();
        if(text.StartsWith(@"\\?\",StringComparison.Ordinal))text=text[4..];
        return text;
    }

    internal static string CleanTitle(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return "Без названия";
        var text=Regex.Replace(value.Replace('\r',' ').Replace('\n',' '),@"\s+"," ").Trim();
        if(text.Length==0)return "Без названия";
        return text.Length>90?text[..90].TrimEnd()+"…":text;
    }

    internal static string FolderName(string cwd)
    {
        if(string.IsNullOrWhiteSpace(cwd))return "";
        try
        {
            var trimmed=cwd.TrimEnd('\\','/');
            var name=Path.GetFileName(trimmed);
            return name.Length>0?name:trimmed;
        }
        catch(ArgumentException){return cwd;}
    }
}
