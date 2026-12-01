using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Rmb.Host.Core;

namespace Rmb.Host.Presentation;

/// <summary>The owner's draft and field feedback for adding or editing a server.</summary>
public sealed class AddServerViewModel : INotifyPropertyChanged
{
    private readonly IHostEngine _engine;
    private readonly string? _editName;
    private readonly ServerProbe _probe;
    private readonly HashSet<string> _edited = new(StringComparer.Ordinal);
    private readonly HashSet<VariableRowViewModel> _observedVariables = [];
    private IReadOnlyList<ServerProblem> _engineProblems = [];
    private ServerKind _kind;
    private string _name = string.Empty;
    private string _program = string.Empty;
    private string _arguments = string.Empty;
    private string _address = string.Empty;
    private string _workingDirectory = string.Empty;
    private bool _showMoreOptions;
    private bool _submitted;
    private bool _isConfirmingRemove;

    public AddServerViewModel(IHostEngine engine, string? editName, ServerProbe probe)
    {
        _engine = engine;
        _editName = editName;
        _probe = probe;
        Submit = new ViewModelCommand(SubmitDraft);
        AddVariable = new ViewModelCommand(() => Variables.Add(new VariableRowViewModel()));
        AskRemove = new ViewModelCommand(() => SetConfirmingRemove(true), () => IsEdit);
        ConfirmRemove = new ViewModelCommand(RemoveServer, () => IsEdit && IsConfirmingRemove);
        CancelRemove = new ViewModelCommand(() => SetConfirmingRemove(false));
        Variables.CollectionChanged += (_, _) => VariablesChanged();

        if (editName is not null && engine.GetServerDraft(editName) is { } draft)
        {
            _kind = draft.Kind;
            _name = draft.Name;
            _program = draft.Program ?? string.Empty;
            _arguments = CommandLine.Join(draft.Arguments ?? []);
            _address = draft.Address ?? string.Empty;
            _workingDirectory = draft.WorkingDirectory ?? string.Empty;
            foreach (var pair in draft.Environment ?? [])
            {
                Variables.Add(new VariableRowViewModel { Name = pair.Key, Value = pair.Value });
            }

            _showMoreOptions = _workingDirectory.Length != 0 || Variables.Count != 0;
            _edited.Clear();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? Closed;

    public bool IsEdit => _editName is not null;
    public string Title => _editName ?? "Add a server";
    public string SubmitLabel => IsEdit ? "Save changes" : "Add and share";
    public ServerKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value)
            {
                return;
            }

            _kind = value;
            Changed();
            Notify(nameof(IsProgram));
            Notify(nameof(IsAddress));
            Notify(nameof(Warning));
        }
    }

    public bool IsProgram => Kind == ServerKind.Program;
    public bool IsAddress => Kind == ServerKind.Address;
    public string Name { get => _name; set => SetField(ref _name, value, "name"); }
    public string Program
    {
        get => _program;
        set
        {
            var split = CommandLine.SplitPastedProgram(value, _probe.FileExists);
            SetField(ref _program, split.Program, "program");
            if (split.Arguments is { } arguments)
            {
                Arguments = arguments;
            }
        }
    }

    public string Arguments { get => _arguments; set => SetField(ref _arguments, value, "arguments"); }
    public string Address { get => _address; set => SetField(ref _address, value, "address"); }
    public string WorkingDirectory { get => _workingDirectory; set => SetField(ref _workingDirectory, value, "folder"); }
    public ObservableCollection<VariableRowViewModel> Variables { get; } = [];
    public ICommand AddVariable { get; }
    public bool ShowMoreOptions
    {
        get => _showMoreOptions;
        set
        {
            _showMoreOptions = value;
            Notify();
        }
    }

    public string Warning => IsAddress ? HomeViewModel.AddedAddressWarning : HomeViewModel.AddedServerWarning;
    public bool CanSubmit => LocalProblems().Count == 0 && _engineProblems.Count == 0;
    public ICommand Submit { get; }
    public ICommand AskRemove { get; }
    public bool IsConfirmingRemove => _isConfirmingRemove;
    public string RemoveQuestion => $"Remove {_editName}?";
    public string RemoveDetails => "People connected to this PC lose its tools now. Its saved settings, including environment variables, are deleted.";
    public ICommand ConfirmRemove { get; }
    public ICommand CancelRemove { get; }

    public string? ProblemFor(string field) => _submitted || _edited.Contains(field)
        ? _engineProblems.Concat(LocalProblems()).FirstOrDefault(problem => problem.Field == field)?.Message
        : null;

    public string? NameProblem => ProblemFor("name");
    public string? ProgramProblem => ProblemFor("program");
    public string? ArgumentsProblem => ProblemFor("arguments");
    public string? AddressProblem => ProblemFor("address");
    public string? FolderProblem => ProblemFor("folder");
    public string? VariablesProblem => ProblemFor("variables");

    private ServerDraft Draft()
    {
        if (Kind == ServerKind.Address)
        {
            return new(Name, Kind, Address: Address);
        }

        return new(Name, Kind, Program, CommandLine.Split(Arguments), WorkingDirectory: WorkingDirectory,
            Environment: Variables.Select(row => new KeyValuePair<string, string>(row.Name, row.Value)).ToArray());
    }

    private IReadOnlyList<ServerProblem> LocalProblems()
    {
        var names = _engine.Current.Shared.Select(item => item.Name)
            .Concat(_engine.Current.Discovered.Where(item => item.Shared).Select(item => item.Name))
            .Where(name => name != _editName).ToArray();
        try
        {
            return AddedServerRules.Check(Draft(), names, _probe);
        }
        catch (FormatException)
        {
            // Continue validating the other fields when the argument text cannot yet be split.
            var draft = new ServerDraft(Name, Kind, Program, Address: Address, WorkingDirectory: WorkingDirectory,
                Environment: Variables.Select(row => new KeyValuePair<string, string>(row.Name, row.Value)).ToArray());
            var problems = AddedServerRules.Check(draft, names, _probe).ToList();
            var index = problems.FindIndex(problem => problem.Field is "address" or "folder" or "variables");
            problems.Insert(index < 0 ? problems.Count : index, new("arguments", "A quote isn't closed."));
            return problems;
        }
    }

    private void SubmitDraft()
    {
        _submitted = true;
        _engineProblems = [];
        if (LocalProblems().Count == 0)
        {
            var result = _editName is null ? _engine.AddServer(Draft()) : _engine.ChangeServer(_editName, Draft());
            if (result.Done)
            {
                Closed?.Invoke();
                return;
            }

            _engineProblems = result.Problems;
        }

        NotifyProblems();
    }

    private void RemoveServer()
    {
        var result = _engine.RemoveServer(_editName!);
        if (result.Done)
        {
            Closed?.Invoke();
            return;
        }

        _submitted = true;
        _engineProblems = result.Problems;
        SetConfirmingRemove(false);
        NotifyProblems();
    }

    private void SetConfirmingRemove(bool value)
    {
        _isConfirmingRemove = value;
        Notify(nameof(IsConfirmingRemove));
        ((ViewModelCommand)ConfirmRemove).RaiseCanExecuteChanged();
    }

    private void VariablesChanged()
    {
        foreach (var removed in _observedVariables.Where(row => !Variables.Contains(row)).ToArray())
        {
            removed.PropertyChanged -= OnVariableChanged;
            _observedVariables.Remove(removed);
        }

        foreach (var row in Variables)
        {
            if (_observedVariables.Add(row))
            {
                row.PropertyChanged += OnVariableChanged;
                row.Remove = new ViewModelCommand(() => Variables.Remove(row));
            }
        }

        _edited.Add("variables");
        Changed(nameof(Variables));
    }

    private void OnVariableChanged(object? sender, PropertyChangedEventArgs args)
    {
        _edited.Add("variables");
        Changed(nameof(Variables));
    }

    private void SetField(ref string field, string value, string problemField, [CallerMemberName] string? property = null)
    {
        field = value;
        _edited.Add(problemField);
        Changed(property);
    }

    private void Changed([CallerMemberName] string? property = null)
    {
        _engineProblems = [];
        Notify(property);
        NotifyProblems();
    }

    private void NotifyProblems()
    {
        Notify(nameof(CanSubmit));
        Notify(nameof(NameProblem));
        Notify(nameof(ProgramProblem));
        Notify(nameof(ArgumentsProblem));
        Notify(nameof(AddressProblem));
        Notify(nameof(FolderProblem));
        Notify(nameof(VariablesProblem));
    }

    private void Notify([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

public sealed class VariableRowViewModel : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _value = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name
    {
        get => _name;
        set
        {
            if (_name == value)
            {
                return;
            }

            _name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    public string Value
    {
        get => _value;
        set
        {
            if (_value == value)
            {
                return;
            }

            _value = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        }
    }

    public ICommand Remove { get; internal set; } = new ViewModelCommand(() => { }, () => false);
}
