using System.Drawing;
using System.Runtime.InteropServices;
namespace CodexAccounts;

public sealed partial class MainWindow
{
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
    private Icon? meterIcon;
    private string? iconState;
    private void UpdateTrayIcon(Profile? profile)
    {
        if(tray==null || trayIcon==null) return;
        var state=profile==null ? "" : TrayLine(profile);
        if(state==iconState) return;
        Icon? replacement=null;
        if(profile?.Quotas is {} snapshot)
        {
            using var bitmap=new Bitmap(32,32);
            using(var g=Graphics.FromImage(bitmap))
            {
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillEllipse(Brushes.Black,0,0,32,32);
                void Draw(QuotaWindow? q,int offset,int width)
                {
                    using var track=new Pen(Color.FromArgb(65,75,77),width);
                    g.DrawEllipse(track,offset,offset,32-2*offset,32-2*offset);
                    if(q==null)return;
                    var tone=QuotaTone.For(q.Remaining,Old(profile)).Color;
                    using var stroke=new Pen(Color.FromArgb(tone.R,tone.G,tone.B),width);
                    if(q.Remaining<=0) g.FillEllipse(stroke.Brush,13,offset-2,5,5);
                    else g.DrawArc(stroke,offset,offset,32-2*offset,32-2*offset,-90,(float)(3.6*q.Remaining));
                }
                Draw(snapshot.Windows.Short,3,5);
                Draw(snapshot.Windows.Long,10,5);
            }
            var handle=bitmap.GetHicon();
            try { using var borrowed=System.Drawing.Icon.FromHandle(handle); replacement=(Icon)borrowed.Clone(); }
            finally { DestroyIcon(handle); }
        }
        tray.Icon=replacement??trayIcon;
        meterIcon?.Dispose();
        meterIcon=replacement;
        iconState=state;
    }
}
