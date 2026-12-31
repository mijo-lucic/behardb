using System;
using System.Collections.Generic;
using System.Linq;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

public sealed partial class DesignColumnViewModel : ViewModelBase
{
    private readonly StructureColumn? _original;

    internal DesignColumnViewModel(StructureColumn? original, IReadOnlyList<string> types, bool creating, bool readOnly,
        Action changed, Action<DesignColumnViewModel> remove)
    {
        _original = original;
        ReadOnly = readOnly;
        Types = original == null ? types : [original.Type];
        CanDefineKeys = creating;
        Name = original?.Name ?? "";
        Type = original?.Type ?? (types.Contains("text") ? "text" : types[0]);
        PrimaryKey = original?.PrimaryKeyPosition > 0;
        Nullable = original?.Nullable ?? true;
        RemoveCommand = new RelayCommand(() => remove(this), () => IsNew);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Name) or nameof(Type) or nameof(Nullable) or nameof(PrimaryKey)
                or nameof(Unique) or nameof(Identity) or nameof(HasDefault) or nameof(DefaultLiteral))
                changed();
        };
    }

    public IReadOnlyList<string> Types { get; }
    public bool ReadOnly { get; }
    public bool IsNew => _original is null;
    public bool CanDefineKeys { get; }
    public bool CanSetNullable => IsNew && !PrimaryKey && !Identity;
    public bool CanSetDefault => IsNew && !Identity;
    public bool CanEnterDefault => CanSetDefault && HasDefault;
    public string Marker => IsNew ? "+" : Name != _original!.Name ? "→" : "";
    public string KeyLabel => PrimaryKey ? $"PK {_original?.PrimaryKeyPosition}" : "";
    public string Details => _original is null ? "" : string.Join(" · ", new[]
    {
        Name != _original.Name ? $"Renamed from {_original.Name}" : null,
        _original.Generation, _original.DefaultExpression, _original.Comment,
    }.Where(s => !string.IsNullOrEmpty(s)));

    public IRelayCommand RemoveCommand { get; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Marker), nameof(Details))]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial string Type { get; set; }

    [ObservableProperty]
    public partial bool Nullable { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSetNullable), nameof(KeyLabel))]
    public partial bool PrimaryKey { get; set; }

    [ObservableProperty]
    public partial bool Unique { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSetNullable), nameof(CanSetDefault), nameof(CanEnterDefault))]
    public partial bool Identity { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEnterDefault))]
    public partial bool HasDefault { get; set; }

    [ObservableProperty]
    public partial string DefaultLiteral { get; set; } = "";

    partial void OnPrimaryKeyChanged(bool value)
    {
        if (value) Nullable = false;
    }

    partial void OnIdentityChanged(bool value)
    {
        if (!value) return;
        Nullable = false;
        HasDefault = false;
    }

    internal DraftColumn ToDraft() => new(_original?.Id, Name, Type, Nullable, PrimaryKey, Unique,
        Identity, HasDefault ? DefaultLiteral : null);
}
