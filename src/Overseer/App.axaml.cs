using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Overseer.Data;
using Overseer.Services;
using Overseer.ViewModels;
using Overseer.Views;

namespace Overseer;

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
