using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.IO;

namespace CodexAccounts;

// Read only the quota captions in the installed Switcher window. No tokens, web service,
// keystrokes or changes to Switcher. Never match different workspaces by list order.
internal static class SwitcherUsage
{
    internal static string Installed => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Codex Switcher", "codex-switcher.exe");

    private delegate bool WindowFilter(IntPtr hwnd,IntPtr context);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowFilter filter,IntPtr context);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd,System.Text.StringBuilder text,int length);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint pid);

    internal static IntPtr FindWindow()
    {
        foreach (var proc in Process.GetProcessesByName("codex-switcher"))
        using (proc)
        {
            try
            {
                if (!string.Equals(proc.MainModule?.FileName,Installed,StringComparison.OrdinalIgnoreCase)) continue;
                if (proc.MainWindowTitle == "Codex Switcher") return proc.MainWindowHandle;
                IntPtr handle = IntPtr.Zero;
                var pid=proc.Id;
                EnumWindows((hwnd,_)=>{
                    GetWindowThreadProcessId(hwnd,out uint owner);
                    if (owner!=pid || !IsWindowVisible(hwnd)) return true;
                    var name=new System.Text.StringBuilder(100);
                    GetWindowText(hwnd,name,name.Capacity);
                    if (name.ToString()!="Codex Switcher") return true;
                    handle=hwnd;
                    return false;
                },IntPtr.Zero);
                return handle;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) {}
        }
        return IntPtr.Zero;
    }

    internal static Dictionary<string,QuotaSnapshot> Read(IntPtr handle)
    {
        var root = AutomationElement.FromHandle(handle);
        var request = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
        request.Add(AutomationElement.NameProperty);
        using var scope = request.Activate();
        var captions = root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text));
        return Parse(captions.Cast<AutomationElement>().Select(x=>x.Cached.Name?.Trim() ?? "").ToArray(),DateTimeOffset.Now);
    }

    private static TimeSpan? Age(string s)
    {
        if (s == "Just now") return TimeSpan.Zero;
        var match=Regex.Match(s,@"^(\d{1,2})(s|m) ago$");
        if (!match.Success) return null;
        return TimeSpan.FromSeconds(int.Parse(match.Groups[1].Value)*(match.Groups[2].Value=="m"?60:1));
    }

    private static DateTimeOffset? Reset(string absolute,string relative,DateTimeOffset now)
    {
        var stamp=Regex.Match(absolute,@"^\((\p{L}+)\s+(\d{1,2}),\s*(\d{1,2}):(\d\d)\s*([AP]M)?\)$");
        if (stamp.Success)
        {
            string month=stamp.Groups[1].Value;
            int m=Enumerable.Range(1,12).FirstOrDefault(n=>new[]{"ru-RU","en-US"}.Any(lang=>
                CultureInfo.GetCultureInfo(lang).DateTimeFormat.GetMonthName(n).Equals(month,StringComparison.OrdinalIgnoreCase)));
            int d=int.Parse(stamp.Groups[2].Value), h=int.Parse(stamp.Groups[3].Value), min=int.Parse(stamp.Groups[4].Value);
            if (stamp.Groups[5].Value=="PM" && h<12) h+=12;
            if (stamp.Groups[5].Value=="AM" && h==12) h=0;
            if (m>0 && d>0 && h<24 && min<60)
                foreach(int year in new[]{now.Year,now.Year+1})
                {
                    if (d>DateTime.DaysInMonth(year,m)) continue;
                    var dt=new DateTimeOffset(new DateTime(year,m,d,h,min,0,DateTimeKind.Local));
                    if (dt>=now.AddMinutes(-3) && dt<=now.AddDays(8)) return dt;
                }
        }
        var span=Regex.Match(relative,@"resets\s+(?:(\d{1,3})h\s*)?(\d{1,2})m");
        if (!span.Success) return null;
        int hours=span.Groups[1].Success?int.Parse(span.Groups[1].Value):0;
        return now.AddMinutes(hours*60+int.Parse(span.Groups[2].Value));
    }

    internal static Dictionary<string,QuotaSnapshot> Parse(string[] lines,DateTimeOffset now)
    {
        Dictionary<string,QuotaSnapshot> rows = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> ambiguous = new(StringComparer.OrdinalIgnoreCase);
        string? email=null;
        QuotaWindow? shortWindow=null,longWindow=null;
        string At(int i) => i<lines.Length ? lines[i] : "";
        for(int i=0;i<lines.Length;i++)
        {
            string line=lines[i];
            if (line.Contains('@') && SignInRequest.IsEmail(line))
            {
                email=line;
                shortWindow=longWindow=null;
            }
            if (email==null) continue;
            if (line is "5h limit" or "7d limit" && At(i+2)=="% left" &&
                int.TryParse(At(i+1),out var n) && n is >=0 and <=100)
            {
                var win=new QuotaWindow(n,line=="5h limit"?300:10080,Reset(At(i+4),At(i+3),now));
                if (line=="5h limit") shortWindow=win;
                else longWindow=win;
            }
            if (!line.StartsWith("Last updated:",StringComparison.Ordinal)) continue;
            var age=Age(line=="Last updated:"?At(i+1):line["Last updated:".Length..].Trim());
            if (age.HasValue && age.Value.TotalMinutes<3 && (shortWindow!=null || longWindow!=null))
            {
                if (!rows.TryAdd(email,new(shortWindow,longWindow,now-age.Value,"Switcher"))) ambiguous.Add(email);
            }
            email=null;
        }
        foreach(var emailKey in ambiguous) rows.Remove(emailKey);
        return rows;
    }
}
