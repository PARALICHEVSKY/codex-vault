using System.Diagnostics;
using System.IO;

namespace CodexAccounts;

public sealed partial class App
{
    private static void VerifyDesktopCycle(Action changeProfile,Action<bool> busy)
    {
        DesktopState desktop=new([17],true,true,false),off=new([],false,false,false);
        void Case(string expected,DesktopState initial,bool reopen=true,bool stuck=false,
            bool cancel=false,bool fail=false,bool missing=false,bool apply=false)
        {
            var state=initial;
            var trace="";
            using var stop=new CancellationTokenSource();
            void Close(bool hard)
            {
                trace+=hard?"F":"C";
                if(!stuck || hard)state=off;
                if(cancel)stop.Cancel();
            }
            void Switch()
            {
                Need(!state.Busy,"operation only after confirmed shutdown");
                trace+="S";
                if(fail)throw new IOException();
                if(apply){busy(false);changeProfile();}
            }
            void Open(){trace+="O";if(!missing)state=desktop;}
            try
            {
                DesktopRestart.Run(initial,()=>state,Close,Switch,Open,
                    reopen,_=>{},stop.Token,0).GetAwaiter().GetResult();
            }
            catch(InvalidOperationException){trace+="!";}
            catch(OperationCanceledException){trace+="-";}
            catch(IOException){trace+="X";}
            Need(trace==expected,"desktop sequence "+expected+" != "+trace);
        }
        int opened=0;
        var revealed=DesktopRestart.Reveal(new([],true,true,false),()=>desktop,()=>opened++,CancellationToken.None)
            .GetAwaiter().GetResult();
        Need(revealed==desktop && opened==1,"bring hidden Codex back from tray");
        DesktopRestart.Reveal(off,()=>desktop,()=>opened++,CancellationToken.None).GetAwaiter().GetResult();
        Need(opened==1,"no spurious launch before switch");
        Case("!",new([],false,true,true));
        Case("!",new([17],true,true,true));
        Case("!",new([],true,true,false));
        // Codex that ignores CloseMainWindow is force-closed automatically after the graceful timeout, without a prompt.
        Case("CFSO",desktop,stuck:true);
        Case("CFS",desktop,stuck:true,reopen:false);
        Case("C-",desktop,stuck:true,cancel:true);
        Case("CO-",desktop,cancel:true);
        Case("CSOX",desktop,fail:true);
        Case("CSO!",desktop,missing:true);
        Case("CS",desktop,reopen:false);
        Case("SO",off);
        Case("CSO",desktop,apply:true);
    }
}
