using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Rmb.Bridge.Presentation;

/// <summary>The Bridge's first-run setup.</summary>
public sealed class BridgeSetupViewModel(Uri? packagedRelay, string defaultDeviceName) : INotifyPropertyChanged
{
    private string _deviceName = defaultDeviceName;
    private string _relayAddress = packagedRelay?.AbsoluteUri ?? string.Empty;
    private string _errorText = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title => "Set up the Bridge";

    public string Intro => "Give this PC a name. The person you help sees it when you ask to connect.";

    public string DeviceNameLabel => "Name of this PC";

    public string DeviceName
    {
        get => _deviceName;
        set => SetText(ref _deviceName, value, nameof(DeviceName));
    }

    public bool ShowsRelay { get; } = packagedRelay is null;

    public string RelayLabel => "Relay address";

    public string RelayHint => "The address of your relay. It starts with wss://";

    public string RelayAddress
    {
        get => _relayAddress;
        set => SetText(ref _relayAddress, value, nameof(RelayAddress));
    }

    public string SaveText => "Start the Bridge";

    public string CancelText => "Cancel";

    public string ErrorText => _errorText;

    public bool TrySave([NotNullWhen(true)] out Uri? relay, [NotNullWhen(true)] out string? deviceName)
    {
        relay = null;
        deviceName = null;
        var name = DeviceName.Trim();
        if (name.EnumerateRunes().Count() is < 1 or > 64)
        {
            SetText(ref _errorText, "Enter a name of 1 to 64 characters.", nameof(ErrorText));
            return false;
        }

        // The authority also exposes an empty user-info component, as in ws://@host.
        if (!Uri.TryCreate(RelayAddress.Trim(), UriKind.Absolute, out var address)
            || address.Scheme is not ("ws" or "wss") || address.Host.Length == 0
            || address.GetLeftPart(UriPartial.Authority).Contains('@'))
        {
            SetText(ref _errorText, "Enter an address starting with ws:// or wss://.", nameof(ErrorText));
            return false;
        }

        relay = address;
        deviceName = name;
        SetText(ref _errorText, string.Empty, nameof(ErrorText));
        return true;
    }

    private void SetText(ref string field, string? value, string propertyName)
    {
        value ??= string.Empty;
        if (field != value)
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
