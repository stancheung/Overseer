using Avalonia.Controls;
using Avalonia.Interactivity;
using SmbFleetBrowser.ViewModels;

namespace SmbFleetBrowser.Views;

public partial class HostEditorWindow : Window
{
    public HostEditorWindow()
    {
        InitializeComponent();
        SaveButton.Click += OnSaveClick;
        CancelButton.Click += OnCancelClick;
    }

    public HostEditorViewModel ViewModel => (HostEditorViewModel)DataContext!;

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (!ViewModel.TryValidate(out _))
        {
            return;
        }

        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
