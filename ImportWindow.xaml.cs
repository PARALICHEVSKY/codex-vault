using System.Windows;

namespace CodexAccounts;

public partial class ImportWindow : Window
{
    internal ImportWindow(MainWindow owner, SwitcherFormat.Batch batch)
    {
        InitializeComponent();
        Owner = owner;
        Resources = owner.Resources;
        Summary.Text = $"Codex Switcher   /   Всего записей в файле — {batch.Total}";
        Count.Text = batch.Profiles.Count.ToString();
        Duplicates.Text = batch.Duplicates.ToString();
        Skipped.Text = batch.Skipped.ToString();
        if (batch.Current > 0) Current.Text = "Для активного аккаунта сохраним свежую сессию из Codex.";
        else Current.Visibility = Visibility.Collapsed;
    }
    private void Confirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
