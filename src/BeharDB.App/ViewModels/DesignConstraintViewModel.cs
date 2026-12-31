using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

/// <summary>A choice in a list, with the words the user sees.</summary>
public sealed record DesignChoice<T>(T Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>A key that a foreign key can refer to.</summary>
public sealed record KeyChoice(ForeignKeyTarget Target)
{
    public override string ToString() => $"{Target.Schema}.{Target.Table} ({string.Join(", ", Target.Columns.Select(c => c.Name))})";
}

/// <summary>One column of a new key, or one condition of a new check.</summary>
public sealed partial class DesignConstraintPart : ViewModelBase
{
    public static IReadOnlyList<DesignChoice<CheckOperator>> Operators { get; } =
    [
        new(CheckOperator.Equal, "="), new(CheckOperator.NotEqual, "≠"), new(CheckOperator.Less, "<"),
        new(CheckOperator.LessOrEqual, "≤"), new(CheckOperator.Greater, ">"), new(CheckOperator.GreaterOrEqual, "≥"),
        new(CheckOperator.In, "is one of"), new(CheckOperator.IsNull, "is NULL"), new(CheckOperator.IsNotNull, "is not NULL"),
    ];

    internal DesignConstraintPart(DesignConstraintViewModel owner, DesignColumnViewModel? column, CheckCondition? condition = null)
    {
        Columns = owner.TableColumns;
        IsCondition = owner.Kind == ConstraintKind.Check;
        CanRemove = !owner.IsForeignKey;
        Column = column;
        Operator = Operators.First(o => o.Value == (condition?.Operator ?? CheckOperator.Equal));
        Values = string.Join("\n", condition?.Values ?? []);
        RemoveCommand = new RelayCommand(() => owner.RemovePart(this));
        MoveUpCommand = new RelayCommand(() => owner.MovePartUp(this));
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Column) or nameof(Operator) or nameof(Values)) owner.PartChanged(this, e.PropertyName);
        };
    }

    public ObservableCollection<DesignColumnViewModel> Columns { get; }
    public bool IsCondition { get; }

    /// <summary>The columns of a foreign key are as many, and in the order, of the key it refers to.</summary>
    public bool CanRemove { get; }

    /// <summary>The order of the columns matters in a key, not that of conditions.</summary>
    public bool CanMove => CanRemove && !IsCondition;
    public IRelayCommand RemoveCommand { get; }
    public IRelayCommand MoveUpCommand { get; }

    /// <summary>The referenced column that this one is paired with, for a foreign key.</summary>
    [ObservableProperty]
    public partial string Pair { get; set; } = "";

    // As in DesignColumnViewModel: a combo box clears these when it leaves the screen.
    public DesignColumnViewModel? Column
    {
        get;
        set
        {
            if (value != null) SetProperty(ref field, value);
        }
    }

    public DesignChoice<CheckOperator> Operator
    {
        get;
        set
        {
            if (value != null && SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(NeedsValue));
                OnPropertyChanged(nameof(ValueHint));
            }
        }
    } = null!;

    /// <summary>One literal, or one on each line for a list.</summary>
    [ObservableProperty]
    public partial string Values { get; set; }

    public bool NeedsValue => IsCondition && Operator.Value is not (CheckOperator.IsNull or CheckOperator.IsNotNull);
    public string ValueHint => Operator.Value == CheckOperator.In ? "One value on each line" : "Value";

    internal CheckCondition ToCondition(int column)
    {
        string text = Values ?? "";
        return new(column, Operator.Value, !NeedsValue ? [] : Operator.Value != CheckOperator.In ? [text]
            : [.. text.Split('\n').Select(v => v.TrimEnd('\r')).Where(v => v.Length > 0)]);
    }
}

/// <summary>
/// A constraint of a table design. The definition of an existing one only changes by removing it and adding another.
/// </summary>
public sealed partial class DesignConstraintViewModel : ViewModelBase
{
    public static IReadOnlyList<DesignChoice<ReferentialAction>> Actions { get; } =
    [
        new(ReferentialAction.NoAction, "No action"), new(ReferentialAction.Restrict, "Restrict"), new(ReferentialAction.Cascade, "Cascade"),
        new(ReferentialAction.SetNull, "Set NULL"), new(ReferentialAction.SetDefault, "Set default"),
    ];

    public static IReadOnlyList<DesignChoice<ConstraintTiming>> Timings { get; } =
    [
        new(ConstraintTiming.NotDeferrable, "At each statement"), new(ConstraintTiming.InitiallyImmediate, "At each statement, can be deferred"),
        new(ConstraintTiming.InitiallyDeferred, "At commit"),
    ];

    private readonly StructureConstraint? _original;
    private readonly Func<string> _tableName;
    private readonly int _identifierBytes;
    private readonly Func<DesignConstraintViewModel, IEnumerable<string>> _otherNames;
    private readonly Action<object, string> _changed;
    private string _suggestion = "";
    private bool _isBuilding = true;

    /// <param name="otherNames">The names that the other constraints of the design will have.</param>
    internal DesignConstraintViewModel(StructureConstraint? original, DraftConstraint draft, ObservableCollection<DesignColumnViewModel> columns,
        IReadOnlyList<KeyChoice> keys, Func<string> tableName, int identifierBytes,
        Func<DesignConstraintViewModel, IEnumerable<string>> otherNames, bool creating, bool readOnly,
        Action<object, string> changed, Action<DesignConstraintViewModel> remove)
    {
        _original = original;
        _tableName = tableName;
        _identifierBytes = identifierBytes;
        _otherNames = otherNames;
        _changed = changed;
        Kind = draft.Kind;
        TableColumns = columns;
        // A key that has disappeared from the list since is still what the draft refers to.
        Keys = draft.Target is null || keys.Any(k => k.Target == draft.Target) ? keys : [.. keys, new KeyChoice(draft.Target)];
        CanEdit = !readOnly && original?.CanEdit != false;
        CanSkipValidation = IsNew && !creating && Kind is (ConstraintKind.ForeignKey or ConstraintKind.Check);
        Name = draft.Name;
        Removed = draft.Removed;
        Validated = draft.Validated;
        MatchFull = draft.MatchFull;
        MatchAny = draft.Check?.MatchAny == true;
        Timing = Timings.First(t => t.Value == draft.Timing);
        OnUpdate = Actions.First(a => a.Value == draft.OnUpdate);
        OnDelete = Actions.First(a => a.Value == draft.OnDelete);
        Target = Keys.FirstOrDefault(k => k.Target == draft.Target);
        foreach (int column in draft.Columns) Parts.Add(new(this, column < 0 ? null : columns[column]));
        foreach (var condition in draft.Check?.Conditions ?? [])
            Parts.Add(new(this, condition.Column < 0 ? null : columns[condition.Column], condition));
        ShowPairs();
        _suggestion = Suggest();
        if (IsNew && Name.Length == 0) Name = _suggestion;
        RemoveCommand = new RelayCommand(() =>
        {
            if (IsNew) remove(this);
            else Removed = !Removed;
        }, () => CanEdit);
        AddPartCommand = new RelayCommand(() =>
        {
            Parts.Add(new(this, null));
            Changed(Parts, "Count");
        }, () => CanEdit);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Name) or nameof(Removed) or nameof(Validated) or nameof(MatchFull) or nameof(MatchAny)
                or nameof(Timing) or nameof(OnUpdate) or nameof(OnDelete) or nameof(Target)) Changed(this, e.PropertyName);
        };
        _isBuilding = false;
    }

    public ConstraintKind Kind { get; }
    public ObservableCollection<DesignColumnViewModel> TableColumns { get; }
    public IReadOnlyList<KeyChoice> Keys { get; }
    public ObservableCollection<DesignConstraintPart> Parts { get; } = [];
    public bool IsNew => _original is null;
    public bool CanEdit { get; }
    public bool CanRename => CanEdit && !Removed;
    public bool IsForeignKey => Kind == ConstraintKind.ForeignKey;
    public bool IsNewForeignKey => IsNew && IsForeignKey;
    public bool IsNewCheck => IsNew && Kind == ConstraintKind.Check;

    /// <summary>The columns of a foreign key follow from the key it refers to.</summary>
    public bool CanAddPart => IsNew && !IsForeignKey;
    public string AddPartText => Kind == ConstraintKind.Check ? "+ Condition" : "+ Column";
    public bool CanSkipValidation { get; }
    public bool CanValidate => CanEdit && _original is { Validated: false, Enforced: true };
    public string Definition => _original is null ? "" : _original.Definition;
    public string Marker => IsNew ? "+" : Removed ? "−"
        : Name != _original!.Name || Timing.Value != _original.Timing || Validated != _original.Validated ? "~" : "";
    public string RemoveText => IsNew ? "Remove new constraint" : Removed ? "Keep this constraint" : "Remove constraint";
    public string KindText => Kind switch
    {
        ConstraintKind.PrimaryKey => "Primary key",
        ConstraintKind.Unique => "Unique",
        ConstraintKind.ForeignKey => "Foreign key",
        ConstraintKind.Check => "Check",
        ConstraintKind.NotNull => "Not null",
        _ => "Other",
    };

    public IRelayCommand RemoveCommand { get; }
    public IRelayCommand AddPartCommand { get; }

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial bool Removed { get; set; }

    /// <summary>For a new constraint: check the rows that exist. For an unvalidated one: check them now.</summary>
    [ObservableProperty]
    public partial bool Validated { get; set; }

    [ObservableProperty]
    public partial bool MatchFull { get; set; }

    [ObservableProperty]
    public partial bool MatchAny { get; set; }

    public DesignChoice<ConstraintTiming> Timing
    {
        get;
        set
        {
            if (value != null) SetProperty(ref field, value);
        }
    } = Timings[0];

    public DesignChoice<ReferentialAction> OnUpdate
    {
        get;
        set
        {
            if (value != null) SetProperty(ref field, value);
        }
    } = Actions[0];

    public DesignChoice<ReferentialAction> OnDelete
    {
        get;
        set
        {
            if (value != null) SetProperty(ref field, value);
        }
    } = Actions[0];

    /// <summary>The key that a new foreign key refers to. Choosing one gives this side as many columns.</summary>
    public KeyChoice? Target
    {
        get;
        set
        {
            if (value is null || !SetProperty(ref field, value) || _isBuilding) return;
            while (Parts.Count > value.Target.Columns.Count) Parts.RemoveAt(Parts.Count - 1);
            while (Parts.Count < value.Target.Columns.Count) Parts.Add(new(this, null));
            ShowPairs();
            Changed(this, nameof(Target));
        }
    }

    private void ShowPairs()
    {
        if (Target is not { } key) return;
        for (int i = 0; i < Parts.Count && i < key.Target.Columns.Count; ++i)
        {
            var column = key.Target.Columns[i];
            Parts[i].Pair = $"→ {column.Name}  {column.Type}";
        }
    }

    internal void PartChanged(DesignConstraintPart part, string property) => Changed(part, property);

    internal void RemovePart(DesignConstraintPart part)
    {
        if (IsForeignKey || !Parts.Remove(part)) return;
        Changed(Parts, "Count");
    }

    internal void MovePartUp(DesignConstraintPart part)
    {
        int index = Parts.IndexOf(part);
        if (index <= 0 || !part.CanMove) return;
        Parts.Move(index, index - 1);
        Changed(Parts, "Order");
    }

    /// <summary>A new column that is taken out of the design is taken out of its keys as well.</summary>
    internal void Forget(DesignColumnViewModel column)
    {
        for (int i = Parts.Count - 1; i >= 0; --i)
        {
            if (Parts[i].Column != column) continue;
            if (IsForeignKey) Parts[i] = new(this, null);
            else Parts.RemoveAt(i);
        }
        ShowPairs();
    }

    private void Changed(object source, string property)
    {
        if (_isBuilding) return;
        // The suggested name follows the columns until the user writes another.
        string suggestion = Suggest();
        if (IsNew && Name == _suggestion && property != nameof(Name))
        {
            _suggestion = suggestion;
            _isBuilding = true;
            Name = suggestion;
            _isBuilding = false;
        }
        OnPropertyChanged(nameof(Marker));
        OnPropertyChanged(nameof(CanRename));
        OnPropertyChanged(nameof(RemoveText));
        _changed(source, property);
    }

    private string Suggest()
    {
        string columns = string.Join("_", Parts.Select(p => p.Column?.Name).Where(n => !string.IsNullOrEmpty(n)).Distinct());
        string start = Kind == ConstraintKind.PrimaryKey || columns.Length == 0 ? _tableName() : $"{_tableName()}_{columns}";
        string end = Kind switch
        {
            ConstraintKind.PrimaryKey => "_pkey",
            ConstraintKind.Unique => "_key",
            ConstraintKind.ForeignKey => "_fkey",
            _ => "_check",
        };
        while (start.Length > 0 && Encoding.UTF8.GetByteCount(start + end) > _identifierBytes)
            start = start[..^(char.IsLowSurrogate(start[^1]) ? 2 : 1)];
        var taken = _otherNames(this).ToHashSet(StringComparer.Ordinal);
        string name = start + end;
        for (int i = 1; taken.Contains(name); ++i) name = $"{start}{end}{i}";
        return name;
    }

    internal DraftConstraint ToDraft()
    {
        int Position(DesignConstraintPart part) => part.Column is null ? -1 : TableColumns.IndexOf(part.Column);

        var draft = new DraftConstraint(_original?.Id, Name ?? "", Kind) { Removed = Removed, Timing = Timing.Value, Validated = Validated };
        if (!IsNew) return draft;
        return Kind == ConstraintKind.Check
            ? draft with { Check = new([.. Parts.Select(p => p.ToCondition(Position(p)))], MatchAny) }
            : draft with
            {
                Columns = [.. Parts.Select(Position)],
                Target = Target?.Target,
                OnUpdate = OnUpdate.Value,
                OnDelete = OnDelete.Value,
                MatchFull = MatchFull,
            };
    }
}
