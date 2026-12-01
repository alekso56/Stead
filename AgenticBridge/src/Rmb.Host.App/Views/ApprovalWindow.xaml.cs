using System.Windows;
using Rmb.Host.Presentation;
using Rmb.Ui.Theme;

namespace Rmb.Host.App.Views;

public sealed partial class ApprovalWindow : Window
{
    public ApprovalWindow(ApprovalViewModel approval)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        DataContext = approval;
        PromptKeyboard.SetDeny(this, DenyButton, approval.Deny);
    }
}
