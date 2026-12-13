using System.ComponentModel;

namespace Rmb.Bridge.Presentation;

/// <summary>The "Chat with PC owners" tick box (contract M3j-C1 §7.4).</summary>
public sealed class ChatSettingViewModel : INotifyPropertyChanged
{
    public const string Label = "Chat with PC owners";

    public const string Help = "The AI can write to the person at each PC and read their answers. You see the conversation under Chat on each PC.";

    private readonly Action<bool> _changed;
    private bool _on;

    public ChatSettingViewModel(bool on, Action<bool> changed)
    {
        _on = on;
        _changed = changed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsOn
    {
        get => _on;
        set
        {
            if (_on == value)
            {
                return;
            }

            _changed(value);
            _on = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOn)));
        }
    }
}
