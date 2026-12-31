using System;
using System.Collections.Generic;
using System.Linq;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

/// <summary>One column of a table design: how it is, and how it should become.</summary>
public sealed partial class DesignColumnViewModel : ViewModelBase
{
    /// <summary>The choices for a default beside the expressions.</summary>
    public const string NoDefault = "None", LiteralDefault = "Value";

    // What the user can change. Everything else follows from these.
    private static readonly HashSet<string> Edits =
    [
        nameof(Name), nameof(Type), nameof(Nullable), nameof(PrimaryKey), nameof(Unique), nameof(Identity), nameof(IdentityAlways),
        nameof(DefaultOption), nameof(DefaultLiteral), nameof(Comment), nameof(ExplicitCast), nameof(Removed),
    ];

    private readonly StructureColumn? _original;
    private readonly DraftColumn? _originalDraft;

    /// <param name="original">The column as the server has it, or null for a new one.</param>
    /// <param name="originalDraft">The same column as an unchanged draft.</param>
    /// <param name="changed">Called with the name of the property that the user changed.</param>
    internal DesignColumnViewModel(StructureColumn? original, DraftColumn? originalDraft, DraftColumn draft, IReadOnlyList<string> types,
        IReadOnlyList<string> expressions, bool creating, bool readOnly, Action<DesignColumnViewModel, string> changed,
        Action<DesignColumnViewModel> remove, Action<DesignColumnViewModel> moveUp)
    {
        _original = original;
        _originalDraft = originalDraft;
        ReadOnly = readOnly;
        Types = types;
        CanDefineKeys = creating;
        string? kept = original?.DefaultExpression;
        DefaultOptions = [NoDefault, LiteralDefault, .. expressions, .. kept is null || expressions.Contains(kept) ? Array.Empty<string>() : [kept]];
        Name = draft.Name;
        Type = draft.Type;
        PrimaryKey = draft.PrimaryKey;
        Unique = draft.Unique;
        Identity = draft.Identity;
        IdentityAlways = draft.IdentityAlways;
        Nullable = draft.Nullable;
        DefaultOption = draft.DefaultLiteral != null ? LiteralDefault : draft.DefaultExpression ?? NoDefault;
        DefaultLiteral = draft.DefaultLiteral ?? "";
        Comment = draft.Comment ?? "";
        ExplicitCast = draft.ExplicitCast;
        Removed = draft.Removed;
        // A new column just goes away; an existing one stays in the list, marked, until the removal is applied.
        RemoveCommand = new RelayCommand(() =>
        {
            if (IsNew) remove(this);
            else Removed = !Removed;
        }, () => !ReadOnly);
        MoveUpCommand = new RelayCommand(() => moveUp(this), () => IsNew && !ReadOnly);
        PropertyChanged += (_, e) =>
        {
            if (!Edits.Contains(e.PropertyName ?? "")) return;
            Refresh();
            changed(this, e.PropertyName!);
        };
    }

    private void Refresh()
    {
        foreach (string name in new[]
        {
            nameof(Marker), nameof(Details), nameof(CanRename), nameof(CanChange), nameof(CanSetNullable), nameof(CanSetIdentity),
            nameof(CanSetDefault), nameof(CanEnterDefault), nameof(CanChooseIdentityMode), nameof(CanCast), nameof(RemoveText),
        }) OnPropertyChanged(name);
    }

    public IReadOnlyList<string> Types { get; }
    public IReadOnlyList<string> DefaultOptions { get; }
    public bool ReadOnly { get; }
    public bool IsNew => _original is null;

    /// <summary>Keys of a new table can be checked in the list; those of an existing one are under Constraints.</summary>
    public bool CanDefineKeys { get; }
    private bool IsComputed => _original?.IsComputed == true;
    private bool TypeChanged => !IsNew && Type != _original!.Type;

    public bool CanRename => !ReadOnly && !Removed;
    public bool CanChange => CanRename && !IsComputed;
    public bool CanSetNullable => CanChange && !PrimaryKey && !Identity;
    public bool CanSetIdentity => CanChange;
    public bool CanSetDefault => CanChange && !Identity;
    public bool CanEnterDefault => CanSetDefault && DefaultOption == LiteralDefault;
    public bool CanChooseIdentityMode => CanChange && Identity;
    public bool CanCast => CanChange && TypeChanged;
    public string Marker => IsNew ? "+" : Removed ? "−" : ToDraft() != _originalDraft ? "~" : "";
    public string KeyLabel => PrimaryKey ? $"PK {_original?.PrimaryKeyPosition}" : "";
    public string RemoveText => IsNew ? "Remove new column" : Removed ? "Keep this column" : "Remove column";

    /// <summary>What a change replaces, and what the other fields do not show.</summary>
    public string Details => _original is null ? "" : string.Join(" · ", new[]
    {
        Removed ? "Will be removed with its values" : null,
        Name != _original.Name ? $"Renamed from {_original.Name}" : null,
        TypeChanged ? $"Was {_original.Type}" : null,
        _original.Generation, _original.DefaultExpression, _original.Comment,
    }.Where(s => !string.IsNullOrEmpty(s)));

    public IRelayCommand RemoveCommand { get; }
    public IRelayCommand MoveUpCommand { get; }

    /// <summary>Shows the fields that are needed less often. Not a change to the design.</summary>
    [ObservableProperty]
    public partial bool ShowsMore { get; set; }

    [ObservableProperty]
    public partial string Name { get; set; }

    // A combo box that leaves the screen clears what it is bound to. That is not a choice of the user.
    public string Type
    {
        get;
        set
        {
            if (value != null) SetProperty(ref field, value);
        }
    } = "";

    [ObservableProperty]
    public partial bool Nullable { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(KeyLabel))]
    public partial bool PrimaryKey { get; set; }

    [ObservableProperty]
    public partial bool Unique { get; set; }

    [ObservableProperty]
    public partial bool Identity { get; set; }

    /// <summary>The server refuses a value given by an insert.</summary>
    [ObservableProperty]
    public partial bool IdentityAlways { get; set; }

    public string DefaultOption
    {
        get;
        set
        {
            if (value != null) SetProperty(ref field, value);
        }
    } = NoDefault;

    [ObservableProperty]
    public partial string DefaultLiteral { get; set; }

    [ObservableProperty]
    public partial string Comment { get; set; }

    [ObservableProperty]
    public partial bool ExplicitCast { get; set; }

    [ObservableProperty]
    public partial bool Removed { get; set; }

    partial void OnPrimaryKeyChanged(bool value)
    {
        if (value) Nullable = false;
    }

    partial void OnIdentityChanged(bool value)
    {
        if (!value)
        {
            IdentityAlways = false;
            return;
        }
        Nullable = false;
        DefaultOption = NoDefault;
    }

    internal DraftColumn ToDraft() => new(_original?.Id, Name ?? "", Type, Nullable, PrimaryKey, Unique, Identity,
        DefaultOption == LiteralDefault ? DefaultLiteral ?? "" : null)
    {
        IdentityAlways = IdentityAlways,
        DefaultExpression = DefaultOption is NoDefault or LiteralDefault ? null : DefaultOption,
        Comment = string.IsNullOrEmpty(Comment) ? null : Comment,
        ExplicitCast = ExplicitCast && TypeChanged,
        Removed = Removed,
    };
}
