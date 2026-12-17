using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;

namespace CodexAccounts;

internal sealed record PilotChat(string ThreadId,string RolloutPath,long Offset);

// Locates the Codex chat that is currently being written and checks whether a new
// user message arrived after the continuation was submitted. Read-only: never writes
// to Codex files.
internal static partial class CodexChat
{
    [GeneratedRegex(@"([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\.jsonl$",RegexOptions.IgnoreCase)]
    private static partial Regex RolloutName();

    internal static string? ThreadIdFromPath(string path)
    {
        var match=RolloutName().Match(path);
        return match.Success?match.Groups[1].Value.ToLowerInvariant():null;
    }

    internal static PilotChat? LatestRollout(string home)
    {
        var root=Path.Combine(home,"sessions");
        if(!Directory.Exists(root))return null;
        try
        {
            var files=new DirectoryInfo(root).EnumerateFiles("rollout-*.jsonl",SearchOption.AllDirectories)
                .OrderByDescending(f=>f.LastWriteTimeUtc).Take(12).ToList();
            foreach(var file in files)
            {
                var id=ThreadIdFromPath(file.Name);
                if(id==null || IsSubagent(file.FullName))continue;
                long length=0;
                try{length=file.Length;}catch(IOException){}
                return new PilotChat(id,file.FullName,length);
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        return null;
    }

    private static bool IsSubagent(string path)
    {
        try
        {
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var buffer=new byte[4096];
            int read=stream.Read(buffer,0,buffer.Length);
            var head=Encoding.UTF8.GetString(buffer,0,read);
            if(!head.Contains("\"type\":\"session_meta\"",StringComparison.Ordinal))return false;
            return head.Contains("\"parent_thread_id\"",StringComparison.Ordinal) ||
                   head.Contains("\"source\":{\"subagent\"",StringComparison.Ordinal);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }

    internal static PilotChat? FindRollout(string home,string threadId,string? rolloutPath=null)
    {
        if(!Guid.TryParse(threadId,out _))return null;
        var path=CodexState.CleanPath(rolloutPath);
        if(path.Length>0 && File.Exists(path))
        {
            long length=0;try{length=new FileInfo(path).Length;}catch(IOException){}
            return new PilotChat(threadId,path,length);
        }
        try
        {
            var root=Path.Combine(home,"sessions");
            if(!Directory.Exists(root))return null;
            foreach(var file in new DirectoryInfo(root).EnumerateFiles("rollout-*.jsonl",SearchOption.AllDirectories))
            {
                var id=ThreadIdFromPath(file.Name);
                if(!string.Equals(id,threadId,StringComparison.OrdinalIgnoreCase))continue;
                long length=0;try{length=file.Length;}catch(IOException){}
                return new PilotChat(threadId,file.FullName,length);
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        return null;
    }

    internal static bool HasUserMessageSince(string path,long offset)
    {
        try
        {
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(stream.Length<=offset)return false;
            long start=Math.Max(offset,Math.Max(0,stream.Length-4*1024*1024));
            stream.Seek(start,SeekOrigin.Begin);
            using var copy=new MemoryStream();
            stream.CopyTo(copy);
            var text=Encoding.UTF8.GetString(copy.GetBuffer(),0,(int)copy.Length);
            return text.Contains("\"role\":\"user\"",StringComparison.Ordinal) ||
                   text.Contains("\"role\": \"user\"",StringComparison.Ordinal) ||
                   text.Contains("\"user_message\"",StringComparison.Ordinal);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }
}

// Sends the continuation text into the Codex window through normal keyboard input:
// bring the window forward, click the composer at the bottom of the chat, replace the
// draft with our text via the clipboard and press Enter.
internal static class CodexInput
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT{public int dx,dy;public uint mouseData,dwFlags,time;public UIntPtr dwExtraInfo;}
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT{public ushort wVk,wScan;public uint dwFlags,time;public UIntPtr dwExtraInfo;}
    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION{[FieldOffset(0)]public MOUSEINPUT mi;[FieldOffset(0)]public KEYBDINPUT ki;}
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT{public uint type;public INPUTUNION u;}

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd,int nCmdShow);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd,out uint processId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach,uint idAttachTo,bool attach);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd,out RECT rect);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code,uint mapType);
    [DllImport("user32.dll",SetLastError=true)] private static extern uint SendInput(uint count,INPUT[] inputs,int size);

    private const uint KeyUp=0x0002;
    private const uint MouseMove=0x0001,MouseDown=0x0002,MouseUp=0x0004,MouseAbsolute=0x8000,MouseVirtualDesk=0x4000;

    internal static bool WindowRect(IntPtr hwnd,out int left,out int top,out int right,out int bottom)
    {
        if(hwnd!=IntPtr.Zero && GetWindowRect(hwnd,out var rect) && rect.Right>rect.Left && rect.Bottom>rect.Top)
        {left=rect.Left;top=rect.Top;right=rect.Right;bottom=rect.Bottom;return true;}
        left=top=right=bottom=0;return false;
    }

    internal static bool Focus(IntPtr hwnd)
    {
        if(hwnd==IntPtr.Zero)return false;
        if(IsIconic(hwnd))ShowWindow(hwnd,9); // SW_RESTORE
        var foreground=GetForegroundWindow();
        uint other=foreground==IntPtr.Zero?0:GetWindowThreadProcessId(foreground,out _);
        uint current=GetCurrentThreadId();
        if(other!=0 && other!=current)AttachThreadInput(current,other,true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if(other!=0 && other!=current)AttachThreadInput(current,other,false);
        }
        if(GetForegroundWindow()==hwnd)return true;
        Tap(0x12); // a synthetic Alt tap releases the Windows foreground lock
        SetForegroundWindow(hwnd);
        return GetForegroundWindow()==hwnd;
    }

    // Codex opens in its normal 1090×760 window when relaunched; autopilot works in a
    // maximized window so the composer is always in the same place and the user keeps
    // the full-size Codex they had before the switch.
    internal static void MaximizeAndFocus(IntPtr hwnd)
    {
        if(hwnd==IntPtr.Zero)return;
        if(IsIconic(hwnd))ShowWindow(hwnd,9);
        if(!IsZoomed(hwnd))ShowWindow(hwnd,3); // SW_MAXIMIZE
        Focus(hwnd);
    }

    internal static void Click(int x,int y)
    {
        int left=GetSystemMetrics(76),top=GetSystemMetrics(77),width=GetSystemMetrics(78),height=GetSystemMetrics(79);
        if(width<=0 || height<=0){left=0;top=0;width=GetSystemMetrics(0);height=GetSystemMetrics(1);}
        int nx=(int)Math.Round((x-left)*65535.0/Math.Max(1,width-1));
        int ny=(int)Math.Round((y-top)*65535.0/Math.Max(1,height-1));
        nx=Math.Clamp(nx,0,65535);ny=Math.Clamp(ny,0,65535);
        var inputs=new[]
        {
            Mouse(nx,ny,MouseMove|MouseAbsolute|MouseVirtualDesk),
            Mouse(0,0,MouseDown),
            Mouse(0,0,MouseUp)
        };
        SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<INPUT>());
    }

    internal static void Chord(ushort modifier,ushort key)
    {
        var inputs=new[]{Key(modifier,false),Key(key,false),Key(key,true),Key(modifier,true)};
        SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<INPUT>());
    }

    internal static void Tap(ushort key)
    {
        var inputs=new[]{Key(key,false),Key(key,true)};
        SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<INPUT>());
    }

    private static INPUT Mouse(int dx,int dy,uint flags)=>new(){type=0,u=new INPUTUNION{mi=new MOUSEINPUT{dx=dx,dy=dy,dwFlags=flags}}};

    private static INPUT Key(ushort vk,bool up)=>new(){type=1,u=new INPUTUNION{ki=new KEYBDINPUT{
        wVk=vk,wScan=(ushort)MapVirtualKey(vk,0),dwFlags=up?KeyUp:0}}};

    internal static async Task<bool> SetClipboardTextAsync(string text,CancellationToken token)
    {
        for(int attempt=0;attempt<12;attempt++)
        {
            token.ThrowIfCancellationRequested();
            try{Clipboard.SetText(text);return true;}
            catch(COMException){await Task.Delay(50,token);}
        }
        return false;
    }
}
