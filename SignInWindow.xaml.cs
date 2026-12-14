using System.Net.Mail;
using System.Windows;

namespace CodexAccounts;

internal sealed record SignInRequest(string Email, string Label)
{
    internal static bool IsEmail(string value) =>
        !value.Any(char.IsWhiteSpace) && !value.Contains(':') &&
        MailAddress.TryCreate(value, out var address) &&
        address.Address.Equals(value, StringComparison.OrdinalIgnoreCase);

    internal bool Matches(Identity identity) =>
        string.Equals(Email, identity.Email, StringComparison.OrdinalIgnoreCase);
}

public partial class SignInWindow : Window
{
    private readonly string? activeEmail;
    internal SignInRequest? Request { get; private set; }

    internal SignInWindow(MainWindow owner, string? activeEmail)
    {
        this.activeEmail = activeEmail;
        InitializeComponent();
        Owner = owner;
        Resources = owner.Resources;
        Loaded += (_, _) => EmailField.Focus();
    }

    private void Continue(object sender, RoutedEventArgs args)
    {
        var email = EmailField.Text.Trim();
        if (!SignInRequest.IsEmail(email))
        {
            InputError.Text = "Введи только email аккаунта.";
            InputError.Visibility = Visibility.Visible;
            return;
        }
        if (string.Equals(email, activeEmail, StringComparison.OrdinalIgnoreCase))
        {
            InputError.Text = "Этот аккаунт уже используется. В менеджере нажми «Сохранить текущий вход».";
            InputError.Visibility = Visibility.Visible;
            return;
        }
        Request = new SignInRequest(email, LabelField.Text.Trim());
        DialogResult = true;
    }
}
