using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace CodexAccounts;

public sealed partial class App
{
    private void VerifyBrowserSignIn(string output, string activeEmail)
    {
        const string url = "https://auth.openai.com/oauth/authorize?state=demo";
        const string start = """{"id":4,"result":{"type":"chatgpt","loginId":"test","authUrl":"https://auth.openai.com/oauth/authorize?state=demo"}}""";
        const string other = """{"method":"account/login/completed","params":{"loginId":"other","success":false}}""";
        const string end = """{"method":"account/login/completed","params":{"loginId":"test","success":true}}""";
        const string region = """{"method":"account/login/completed","params":{"loginId":"test","success":false,"error":"403 Forbidden: Country, region, or territory not supported. private-detail"}}""";
        int calls = 0;
        BrowserSignIn.WaitAsync(new StringReader(string.Join("\n", other, start, other, end)), uri =>
        {
            Need(uri.AbsoluteUri == url, "initial login URL intact");
            calls++;
        }, default).GetAwaiter().GetResult();
        Need(calls == 1, "one ready event");
        foreach (var bad in new[] { "https://auth.openai.com.example.test/a?s=1", "http://localhost/auth/callback?code=example",
            "https://auth.openai.com/oauth/authorize?code=example", "http://auth.openai.com/oauth/authorize?s=1" })
        {
            try
            {
                BrowserSignIn.WaitAsync(new StringReader(start.Replace(url, bad) + "\n" + end), _ => calls++, default).GetAwaiter().GetResult();
                throw new Exception("accepted invalid sign-in URL");
            }
            catch (InvalidOperationException) { Need(calls == 1, "no untrusted link"); }
        }
        Need(!BrowserSignIn.Failure("403 forbidden").Message.Contains("регион"), "generic 403 is not specific");
        Need(BrowserSignIn.Failure("address already in use").Message.Contains("занят"), "busy callback port");
        void Snap(SignInWindow dialog, string name)
        {
            dialog.UpdateLayout();
            Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            SavePreview((FrameworkElement)dialog.Content, Path.Combine(output, name + ".png"));
        }
        void Generate(SignInWindow dialog) => dialog.Generate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        int attempts = 0;
        CancellationToken pending = default;
        var signIn = new SignInWindow((MainWindow)MainWindow, false, null, default)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = -16000,
            Attempt = (req, ready, token) =>
            {
                attempts++;
                if (attempts == 1) return BrowserSignIn.WaitAsync(new StringReader(start + "\n" + region), ready, token);
                pending = token;
                ready(new Uri(url));
                return Task.Delay(Timeout.Infinite, token);
            }
        };
        signIn.Show();
        Snap(signIn, "signin");
        Need(signIn.FindName("LabelField") == null && signIn.Generate.IsEnabled, "sign in without profile name");
        Need(attempts == 0 && !signIn.EmailPanel.IsVisible, "no automatic start");
        Generate(signIn);
        Snap(signIn, "signin-region");
        Need(signIn.InputError.IsVisible && signIn.InputError.Text.Contains("регион") &&
            !signIn.InputError.Text.Contains("private-detail") && !signIn.ReadyPanel.IsVisible, "403 message and cleared link");
        Generate(signIn);
        Generate(signIn);
        Snap(signIn, "signin-ready");
        Need(signIn.ReadyPanel.IsVisible && signIn.HostName.Text == "auth.openai.com" && attempts == 2, "one pending attempt, host only");
        signIn.Close();
        Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Need(pending.IsCancellationRequested && signIn.Pending.IsCompletedSuccessfully, "cancel pending link");
        var byEmail = new SignInWindow((MainWindow)MainWindow, true, activeEmail, default)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = -16000,
            Attempt = (_, _, _) => { attempts++; return Task.CompletedTask; }
        };
        byEmail.Show();
        Snap(byEmail, "signin-email");
        Need(byEmail.FindName("LabelField") == null && byEmail.EmailField.IsVisible, "email only");
        byEmail.EmailField.Text = activeEmail;
        Generate(byEmail);
        Need(byEmail.InputError.IsVisible && attempts == 2, "active email guard");
        byEmail.Close();
    }
}
