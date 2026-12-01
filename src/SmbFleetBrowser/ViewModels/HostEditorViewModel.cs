using CommunityToolkit.Mvvm.ComponentModel;

namespace SmbFleetBrowser.ViewModels;

public partial class HostEditorViewModel : ViewModelBase
{
    [ObservableProperty]
    private string _ipAddress = string.Empty;

    [ObservableProperty]
    private string _username = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private string _sharePath = string.Empty;

    [ObservableProperty]
    private string? _displayName;

    [ObservableProperty]
    private string? _domain;

    [ObservableProperty]
    private string _vncPort = "5900";

    [ObservableProperty]
    private string? _vncPassword;

    [ObservableProperty]
    private string _sshPort = "22";

    [ObservableProperty]
    private string? _sshUsername;

    [ObservableProperty]
    private string? _sshPassword;

    [ObservableProperty]
    private string? _sftpHomePath;

    [ObservableProperty]
    private string? _validationMessage;

    public bool IsEdit { get; init; }

    public bool HasValidationMessage => !string.IsNullOrWhiteSpace(ValidationMessage);

    partial void OnValidationMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasValidationMessage));
    }

    public string WindowTitle => IsEdit ? "Edit host" : "Add host";

    public bool TryValidate(out string? error)
    {
        if (string.IsNullOrWhiteSpace(IpAddress))
        {
            error = "IP address is required.";
            ValidationMessage = error;
            return false;
        }

        if (string.IsNullOrWhiteSpace(Username))
        {
            error = "Username is required.";
            ValidationMessage = error;
            return false;
        }

        if (string.IsNullOrWhiteSpace(Password))
        {
            error = "Password is required.";
            ValidationMessage = error;
            return false;
        }

        if (!string.IsNullOrWhiteSpace(VncPort) && ParseVncPort() is null)
        {
            error = "VNC port must be a whole number between 1 and 65535 (leave it empty for 5900).";
            ValidationMessage = error;
            return false;
        }

        if (!string.IsNullOrWhiteSpace(SshPort) && ParseSshPort() is null)
        {
            error = "SSH port must be a whole number between 1 and 65535 (leave it empty for 22).";
            ValidationMessage = error;
            return false;
        }

        error = null;
        ValidationMessage = null;
        return true;
    }

    /// <summary>Null means "use the default port"; an unparsable value is rejected by <see cref="TryValidate"/>.</summary>
    public int? ParseVncPort()
    {
        if (string.IsNullOrWhiteSpace(VncPort))
        {
            return null;
        }

        return int.TryParse(VncPort.Trim(), out var port) && port is > 0 and <= 65535 ? port : null;
    }

    /// <summary>Null means "use the default port"; an unparsable value is rejected by <see cref="TryValidate"/>.</summary>
    public int? ParseSshPort()
    {
        if (string.IsNullOrWhiteSpace(SshPort))
        {
            return null;
        }

        return int.TryParse(SshPort.Trim(), out var port) && port is > 0 and <= 65535 ? port : null;
    }
}
