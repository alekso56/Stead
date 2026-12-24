using System.Windows.Input;

namespace Rmb.Host.Presentation;

/// <summary>A paired device that "Keep it on until I turn it off" doesn't cover (M3n-C1 §3.2, K2).</summary>
public sealed class AskingDeviceViewModel
{
    internal AskingDeviceViewModel(string deviceId, string name, ICommand include)
    {
        DeviceId = deviceId;
        Text = $"{name} still asks you";
        IncludeText = $"Include {name}";
        Include = include;
    }

    public string Text { get; }

    public string IncludeText { get; }

    public ICommand Include { get; }

    internal string DeviceId { get; }
}
