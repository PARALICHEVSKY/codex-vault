using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;

namespace CodexAccounts;

internal sealed record LocalRelease(Version Number,string Exe,string Digest)
{
    internal static readonly Version Current=Version.Parse(typeof(App).Assembly.GetName().Version!.ToString(3));
    private const string PreviousHash="F83441A1DA2F6FEF035512A196CC558ACDB7DD3004CC805523C9797FF5A947CB";
    internal static IEnumerable<LocalRelease> Find(string root)
    {
        foreach(var folder in Directory.EnumerateDirectories(root))
        {
            if(!Version.TryParse(Path.GetFileName(folder),out var version) || version.Build<0 || version.Revision>=0 ||
               version.ToString()!=Path.GetFileName(folder) || version<new Version(2,0,0))continue;
            var exe=Path.Combine(folder,"CodexAccounts.exe");
            try
            {
                if(!File.Exists(exe) || (File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0 ||
                   (File.GetAttributes(exe)&FileAttributes.ReparsePoint)!=0)continue;
                var meta=FileVersionInfo.GetVersionInfo(exe);
                if(meta.OriginalFilename!="CodexAccounts.dll" || meta.ProductName is not ("Codex Vault" or "CodexAccounts")
                    || meta.FileVersion!=version+".0")continue;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){continue;}
            string hash;
            if(version==new Version(2,0,0))hash=PreviousHash;
            else
            {
                var checksum=new FileInfo(exe+".sha256");
                if(!checksum.Exists || checksum.Length>256 || checksum.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                hash=File.ReadAllText(checksum.FullName).Trim().ToUpperInvariant();
                if(hash.Length!=64 || !hash.All(Uri.IsHexDigit))continue;
            }
            yield return new(version,exe,hash);
        }
    }

    internal FileStream Verified()
    {
        var file=File.Open(Exe,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            if(Convert.ToHexString(SHA256.HashData(file))!=Digest)throw new InvalidDataException();
            return file;
        }
        catch {file.Dispose(); throw;}
    }

    internal void Launch()
    {
        using var guard=Verified();
        using var child=Process.Start(new ProcessStartInfo(Exe)
            {WorkingDirectory=Path.GetDirectoryName(Exe)!,UseShellExecute=false})
            ?? throw new InvalidOperationException();
    }
}

public sealed partial class MainWindow
{
    private void AddReleaseActions(Window dialog,StackPanel stack)
    {
        var status=Caption("",13,Subtle);
        status.TextWrapping=TextWrapping.Wrap;
        var actions=new WrapPanel{Margin=new Thickness(-6,6,0,12)};
        void Scan()
        {
            actions.Children.Clear();
            actions.Children.Add(ActionButton("Проверить",Scan));
            try
            {
                var folder=new DirectoryInfo(AppContext.BaseDirectory);
                var available=folder.Name==LocalRelease.Current.ToString() && folder.Parent!=null
                    ? LocalRelease.Find(folder.Parent.FullName).OrderBy(v=>v.Number).ToList():[];
                var latest=available.LastOrDefault(v=>v.Number>LocalRelease.Current);
                var previous=available.LastOrDefault(v=>v.Number<LocalRelease.Current);
                status.Text=latest==null?"Новых локальных сборок нет.":"Доступна локальная сборка "+latest.Number+".";
                foreach(var target in new[]{latest,previous})
                {
                    if(target==null)continue;
                    bool forward=target.Number>LocalRelease.Current;
                    var button=ActionButton((forward?"Обновить до ":"Вернуть ")+target.Number,()=>ChooseRelease(dialog,target),forward);
                    button.ToolTip=target.Exe;
                    actions.Children.Add(button);
                }
            }
            catch(Exception ex) when(ex is not OutOfMemoryException){status.Text="Не удалось проверить локальные версии.";}
        }
        Scan();stack.Children.Add(status);stack.Children.Add(actions);
    }

    private async void ChooseRelease(Window dialog,LocalRelease target)
    {
        if(preview || locked || operation!=null || shuttingDown)return;
        var note=target.Number<LocalRelease.Current?"Предыдущая версия может сбросить аватары. ":"";
        if(MessageBox.Show(dialog,$"Запустить {target.Number}?\n{target.Exe}\n\n{note}Перед переходом сохраним копию профилей. " +
            "Запускай только сборки из доверенной папки. Контрольная сумма проверяет целостность файла.\n\nSHA-256\n"+target.Digest,
            "Codex Vault",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        if(locked || shuttingDown || operation!=null || !dialog.IsVisible)return;
        quotaTimer.Stop();dialog.IsEnabled=false;
        try
        {
            if(pendingCheck!=null)await pendingCheck;
            if(locked || shuttingDown || !dialog.IsVisible || operation!=null)return;
            using var guard=target.Verified();
            if(store.Data.Profiles.Count>0)
            {
                Directory.CreateDirectory(BackupFolder);
                store.ExportLocal(Path.Combine(BackupFolder,$"Before-{LocalRelease.Current}-{DateTime.Now:yyyyMMdd-HHmmssfff}.cabak"));
            }
            ((App)Application.Current).NextRelease=target;
            dialog.Close();
            Close();
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            ((App)Application.Current).NextRelease=null;
            MessageBox.Show("Не удалось проверить сборку или создать копию. Версия не изменена.","Codex Vault");
        }
        finally
        {
            if(!shuttingDown && IsLoaded){dialog.IsEnabled=true;quotaTimer.Start();}
        }
    }
}
