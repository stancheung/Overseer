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

        if (string.IsNullOrWhiteSpace(SharePath))
        {
            error = "Share path is required.";
            ValidationMessage = error;
            return false;
        }

        error = null;
        ValidationMessage = null;
        return true;
    }
}
