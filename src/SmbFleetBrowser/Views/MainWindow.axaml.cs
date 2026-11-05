using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using SmbFleetBrowser.ViewModels;

namespace SmbFleetBrowser.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        vm.RequestHostEditor += ShowHostEditorAsync;
        vm.RequestCsvFile += PickCsvFileAsync;
        _ = vm.RefreshAllCommand.ExecuteAsync(null);
    }

    private async Task<bool> ShowHostEditorAsync(HostEditorViewModel editor)
    {
        var window = new HostEditorWindow
        {
            DataContext = editor,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        return await window.ShowDialog<bool>(this);
    }

    private async Task<string?> PickCsvFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import hosts CSV",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("CSV") { Patterns = ["*.csv"] },
                FilePickerFileTypes.All
            ]
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private void OnFilesDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.SelectedFile?.IsDirectory == true)
        {
            _ = vm.OpenFileEntryCommand.ExecuteAsync(vm.SelectedFile);
        }
    }
}
