using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.Ui.Theme;

namespace Rmb.Host.App.Views;

public sealed partial class AddServerWindow : Window
{
    private readonly AddServerViewModel _model;

    public AddServerWindow(AddServerViewModel model)
    {
        _model = model;
        InitializeComponent();
        DataContext = model;
        WindowFit.Apply(this);
        model.Closed += Close;
        Closed += (_, _) =>
        {
            model.Closed -= Close;
        };
        PromptKeyboard.SetEscape(this, () =>
        {
            if (model.IsConfirmingRemove)
            {
                model.CancelRemove.Execute(null);
            }
            else
            {
                Close();
            }
        });
    }

    private void SelectProgram(object sender, RoutedEventArgs args) => _model.Kind = ServerKind.Program;
    private void SelectAddress(object sender, RoutedEventArgs args) => _model.Kind = ServerKind.Address;
    private void Cancel(object sender, RoutedEventArgs args) => Close();

    private void BrowseProgram(object sender, RoutedEventArgs args)
    {
        var picker = new OpenFileDialog { Title = "Choose the program to run", CheckFileExists = true };
        if (picker.ShowDialog(this) == true)
        {
            _model.Program = picker.FileName;
        }
    }

    private void BrowseFolder(object sender, RoutedEventArgs args)
    {
        var picker = new OpenFolderDialog { Title = "Choose the start-in folder" };
        if (picker.ShowDialog(this) == true)
        {
            _model.WorkingDirectory = picker.FolderName;
        }
    }

    private void LoadVariableValue(object sender, RoutedEventArgs args)
    {
        if (sender is PasswordBox { DataContext: VariableRowViewModel row } box)
        {
            box.Password = row.Value;
        }
    }

    private void VariableValueChanged(object sender, RoutedEventArgs args)
    {
        if (sender is PasswordBox { IsLoaded: true, DataContext: VariableRowViewModel row } box)
        {
            row.Value = box.Password;
        }
    }
}
