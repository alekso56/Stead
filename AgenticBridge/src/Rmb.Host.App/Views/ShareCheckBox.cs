using System.Windows.Controls;

namespace Rmb.Host.App.Views;

public sealed class ShareCheckBox : CheckBox
{
    // The binding reflects the engine's confirmed state. A click only runs the share command.
    protected override void OnToggle()
    {
    }
}
