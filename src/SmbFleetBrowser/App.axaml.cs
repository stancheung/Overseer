using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SmbFleetBrowser.Data;
using SmbFleetBrowser.Services;
using SmbFleetBrowser.ViewModels;
using SmbFleetBrowser.Views;

namespace SmbFleetBrowser;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var repository = new HostRepository(DatabasePaths.GetDatabasePath(), AppServices.CreatePasswordProtector());
            var smb = AppServices.CreateSmbConnectionService();
            var sftp = AppServices.CreateSftpConnectionService();
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainViewModel(repository, smb, sftp)
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
