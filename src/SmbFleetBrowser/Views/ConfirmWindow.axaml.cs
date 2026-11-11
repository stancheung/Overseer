using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SmbFleetBrowser.Views;

public partial class ConfirmWindow : Window
{
    public ConfirmWindow()
    {
        InitializeComponent();
        CancelButton.Click += OnCancelClick;
        ConfirmButton.Click += OnConfirmClick;
    }

    public ConfirmWindow(string title, string message, string confirmText = "Delete", bool destructive = true) : this()
    {
        Title = title;
        WindowTitle.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        if (!destructive)
        {
            ConfirmButton.Classes.Remove("danger");
            ConfirmButton.Classes.Add("accent");
        }
    }

    private void OnConfirmClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
