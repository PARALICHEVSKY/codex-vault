using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace CodexAccounts;

// Only the installed OpenAI.Codex package in this Windows session is a close target.
internal readonly record struct DesktopState(int[] Roots, bool Desktop, bool Cli, bool SeparateCli)
{
    internal bool Busy => Desktop || Cli;
}

internal static class WindowsDesktop
{
    private const string Family="OpenAI.Codex_2p2nqsd0c76g0";
    private static readonly int CurrentSession=Process.GetCurrentProcess().SessionId;
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int GetPackageFamilyName(Microsoft.Win32.SafeHandles.SafeProcessHandle process,
        ref uint length, StringBuilder name);

    private static bool Packaged(Process p)
    {
        uint length=256;
        var name=new StringBuilder((int)length);
        int result=GetPackageFamilyName(p.SafeHandle,ref length,name);
        if(result==15700)return false; // APPMODEL_ERROR_NO_PACKAGE
        if(result!=0)throw new Win32Exception(result);
        return string.Equals(name.ToString(),Family,StringComparison.OrdinalIgnoreCase);
    }

    internal static DesktopState Read()
    {
        List<int> roots=[];
        bool desktop=false,cli=false,separate=false;
        foreach(var name in new[]{"ChatGPT","Codex","Codex Desktop"})
        foreach(var p in Process.GetProcessesByName(name))
        using(p)
        {
            try
            {
                if(p.SessionId!=CurrentSession || p.HasExited)continue;
                bool package=Packaged(p);
                if(name=="ChatGPT" && !package)continue;
                if(name=="Codex" && (!package || string.Equals(
                    Path.GetFileName(Path.GetDirectoryName(p.MainModule?.FileName)),"resources",StringComparison.OrdinalIgnoreCase)))
                {
                    cli=true;
                    separate|=!package;
                    continue;
                }
                if(!package){separate=true;cli=true;continue;}
                desktop=true;
                if(p.MainWindowHandle!=IntPtr.Zero)roots.Add(p.Id);
            }
            catch(InvalidOperationException){} // Process exited while enumerating.
            catch(Win32Exception){separate=true;cli=true;} // Never close an unidentified process.
        }
        return new(roots.ToArray(),desktop,cli,separate);
    }

    internal static Action<bool> Capture(int[] ids,out List<Process> handles)
    {
        var targets=handles=new List<Process>();
        try
        {
            foreach(int id in ids)
            {
                var p=Process.GetProcessById(id);
                targets.Add(p);
                if(!Packaged(p) || p.SessionId!=CurrentSession || p.MainWindowHandle==IntPtr.Zero ||
                    !(p.ProcessName.Equals("ChatGPT",StringComparison.OrdinalIgnoreCase) ||
                      p.ProcessName.Equals("Codex",StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("Состав окон Codex изменился. Повтори переключение.");
            }
        }
        catch
        {
            foreach(var p in targets)p.Dispose();
            throw;
        }
        return force=>{
            foreach(var p in targets)
            {
                if(p.HasExited)continue;
                try {if(force)p.Kill(entireProcessTree:false);else p.CloseMainWindow();}
                catch(InvalidOperationException) when(p.HasExited){}
            }
        };
    }

    internal static void Open()
    {
        using var launcher=Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.Windows),"explorer.exe"),@"shell:AppsFolder\"+Family+"!App"){UseShellExecute=false});
    }
}

internal static class DesktopRestart
{
    internal static async Task<DesktopState> Reveal(DesktopState state,Func<DesktopState> read,
        Action open,CancellationToken cancel)
    {
        if(!state.Desktop || state.SeparateCli || state.Roots.Length!=0)return state;
        cancel.ThrowIfCancellationRequested();
        open();
        for(int i=0;i<24;i++)
        {
            state=read();
            if(state.Roots.Length>0 || state.SeparateCli)return state;
            await Task.Delay(250,cancel);
        }
        throw new InvalidOperationException("Не удалось открыть окно Codex из трея. Профиль не изменён.");
    }

    internal static async Task Run(DesktopState initial,Func<DesktopState> read,Action<bool> close,Func<bool> confirm,
        Action change,Action open,bool reopen,Action<string> status,CancellationToken token,int retries=40)
    {
        if(initial.SeparateCli || (initial.Cli && !initial.Desktop))
            throw new InvalidOperationException("Открыт отдельный Codex CLI или недоступный процесс. Закрой его и повтори. Профиль не изменён.");
        if(initial.Desktop && initial.Roots.Length==0)
            throw new InvalidOperationException("Codex работает в фоне. Открой его окно из трея и снова нажми «Переключить».");
        async Task<bool> WaitFor(Func<DesktopState,bool> condition,CancellationToken cancel)
        {
            for(int i=0;i<retries;i++)
            {
                if(condition(read()))return true;
                await Task.Delay(250,cancel);
            }
            return condition(read());
        }
        async Task Launch()
        {
            status("Запускаю Codex…");
            open();
            if(!await WaitFor(s=>s.Roots.Length!=0,CancellationToken.None))
                throw new InvalidOperationException("Окно Codex пока не появилось.");
        }
        token.ThrowIfCancellationRequested();
        bool requested=false;
        try
        {
            if(initial.Desktop)
            {
                status("Закрываю Codex…");
                requested=true;
                close(false);
                if(!await WaitFor(s=>!s.Busy,token))
                {
                    token.ThrowIfCancellationRequested();
                    var left=read();
                    if(left.Desktop && !left.SeparateCli && confirm())
                    {
                        token.ThrowIfCancellationRequested();
                        close(true);
                        await WaitFor(s=>!s.Busy,token);
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            if(read().Busy)throw new InvalidOperationException("Codex или CLI ещё работает. Переключение отменено, профиль не изменён.");
            status("Применяю профиль…");
            change();
        }
        catch
        {
            if(requested && !read().Busy)
            {
                try{await Launch();}
                catch(Exception ex) when(ex is not OutOfMemoryException)
                {throw new InvalidOperationException("Операция прервана. Проверь активный профиль и открой Codex вручную.");}
            }
            throw;
        }
        if(!reopen)return;
        try{await Launch();}
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {throw new InvalidOperationException("Профиль применён. Запуск Codex не подтверждён. Если окно не появилось, открой Codex вручную.");}
    }
}

public sealed partial class MainWindow
{
    private async Task ChangeWithDesktop(Action change,string success,CancellationToken token)
    {
        var initial=WindowsDesktop.Read();
        string? applied=null;
        void Apply(){change();applied=store.ActiveIdentity()?.Id;}
        bool confirm()=>MessageBox.Show(this,
            "Codex не закрылся за 10 секунд. Завершить его принудительно? Несохранённая работа может быть потеряна.",
            "Переключение профиля",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
        bool reopen=Reopen.IsChecked==true;
        try
        {
            initial=await DesktopRestart.Reveal(initial,WindowsDesktop.Read,WindowsDesktop.Open,token);
            var close=WindowsDesktop.Capture(initial.Roots,out var handles);
            try
            {
                await DesktopRestart.Run(initial,WindowsDesktop.Read,close,confirm,Apply,WindowsDesktop.Open,reopen,msg=>Say(msg),token);
            }
            finally{foreach(var p in handles)p.Dispose();}
        }
        catch(Exception ex) when(ex is ArgumentException or Win32Exception)
        {throw new InvalidOperationException("Не удалось закрыть окно Codex. Проверь открытые окна и повтори переключение.");}
        nextLocal=default;
        if(applied!=null)schedule.Reset(applied);
        if(applied!=store.ActiveIdentity()?.Id)
            throw new InvalidOperationException("После запуска Codex активный профиль изменился. Проверь вход в Codex.");
        Say(success+(reopen?" · Codex открыт":""));
    }
}
