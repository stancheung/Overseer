using Avalonia.Controls;
using Avalonia.Interactivity;
using SmbFleetBrowser.ViewModels;

namespace SmbFleetBrowser.Views;

public partial class FileEditorWindow : Window
{
    private bool _allowClose;
    private bool _confirmingClose;

    public FileEditorWindow()
    {
        InitializeComponent();
        CloseButton.Click += (_, _) => Close();
        DataContextChanged += OnDataContextChanged;
    }

    public FileEditorViewModel ViewModel => (FileEditorViewModel)DataContext!;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is not FileEditorViewModel vm)
        {
            return;
        }

        vm.RequestConfirm += ConfirmAsync;
        _ = vm.LoadCommand.ExecuteAsync(null);
        EditorBox.Focus();
    }

    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var dialog = new ConfirmWindow(title, message, "Discard")
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        return await dialog.ShowDialog<bool>(this);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_allowClose && DataContext is FileEditorViewModel vm && vm.HasUnsavedChanges)
        {
            e.Cancel = true;
            _ = ConfirmAndCloseAsync(vm);
            return;
        }

        base.OnClosing(e);
    }

    private async Task ConfirmAndCloseAsync(FileEditorViewModel vm)
    {
        if (_confirmingClose)
        {
            return;
        }

        _confirmingClose = true;
        try
        {
            if (await vm.ConfirmCloseAsync())
            {
                _allowClose = true;
                Close(vm.SavedAnyChange);
            }
        }
        finally
        {
            _confirmingClose = false;
        }
    }
}
