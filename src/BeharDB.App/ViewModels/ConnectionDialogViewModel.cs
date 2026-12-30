using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BeharDB.App.Services;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

public partial class ConnectionDialogViewModel : ViewModelBase
{
    private readonly ConnectionManager _manager;
    private readonly Guid _id;
    private readonly ConnectionProfile? _existing;

    public ConnectionDialogViewModel(ConnectionManager manager, ConnectionProfile? existing = null)
    {
        _manager = manager;
        _existing = existing;
        Providers = manager.Providers.All.OrderBy(p => p.DisplayName).ToList();
        IsNew = existing is null;
        _id = existing?.Id ?? Guid.NewGuid();

        SelectedProvider = existing is null
            ? Providers.FirstOrDefault()
            : Providers.FirstOrDefault(p => string.Equals(p.Id, existing.ProviderId, StringComparison.OrdinalIgnoreCase));
        Name = existing?.Name ?? "";
        SelectedEnvironment = ConnectionEnvironment.Find(existing?.Environment);
        Host = existing?.Host ?? "localhost";
        Port = (existing?.Port ?? 5432).ToString();
        Database = existing?.Database ?? "postgres";
        Username = existing?.Username ?? "postgres";
        ShowAllDatabases = existing?.ShowAllDatabases ?? false;
        ReadOnly = existing?.ReadOnly ?? false;
        Password = existing is null ? "" : manager.GetPassword(existing) ?? "";
        StatusText = "";
    }

    public IReadOnlyList<IDatabaseProvider> Providers { get; }

    public IReadOnlyList<ConnectionEnvironment> Environments => ConnectionEnvironment.All;

    public bool IsNew { get; }

    public string WindowTitle => IsNew ? "New connection" : "Edit connection";

    [ObservableProperty]
    public partial IDatabaseProvider? SelectedProvider { get; set; }

    [ObservableProperty]
    public partial string Name { get; set; }

    /// <summary>What the database is used for. It only marks the connection.</summary>
    [ObservableProperty]
    public partial ConnectionEnvironment SelectedEnvironment { get; set; }

    [ObservableProperty]
    public partial string Host { get; set; }

    [ObservableProperty]
    public partial string Port { get; set; }

    [ObservableProperty]
    public partial string Database { get; set; }

    /// <summary>List every database of the server under the connection, not only the one above.</summary>
    [ObservableProperty]
    public partial bool ShowAllDatabases { get; set; }

    /// <summary>Refuse everything that would change data on this connection.</summary>
    [ObservableProperty]
    public partial bool ReadOnly { get; set; }

    [ObservableProperty]
    public partial string Username { get; set; }

    [ObservableProperty]
    public partial string Password { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial bool IsError { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>Raised with the profile to save, or null when the dialog is cancelled.</summary>
    public event Action<ConnectionProfile?>? CloseRequested;

    /// <summary>The profile as typed, or null with a message when a field is invalid.</summary>
    public ConnectionProfile? BuildProfile(out string? error)
    {
        error = null;
        if (SelectedProvider is null)
        {
            error = "Choose a database type.";
        }
        else if (string.IsNullOrWhiteSpace(Name))
        {
            error = "Give the connection a name.";
        }
        else if (string.IsNullOrWhiteSpace(Host))
        {
            error = "Enter a host.";
        }
        else if (!int.TryParse(Port, out int port) || port is < 1 or > 65535)
        {
            error = "Port must be a number from 1 to 65535.";
        }
        else
        {
            var profile = new ConnectionProfile
            {
                Id = _id,
                Name = Name.Trim(),
                Environment = SelectedEnvironment.Id,
                ProviderId = SelectedProvider.Id,
                Host = Host.Trim(),
                Port = port,
                Database = string.IsNullOrWhiteSpace(Database) ? null : Database.Trim(),
                ShowAllDatabases = ShowAllDatabases,
                ReadOnly = ReadOnly,
                Username = string.IsNullOrWhiteSpace(Username) ? null : Username.Trim(),
                Password = Password,
            };
            // The dialog has no field for the options, such as SSL Mode, so keep them. They mean nothing to another engine.
            return string.Equals(_existing?.ProviderId, profile.ProviderId, StringComparison.OrdinalIgnoreCase)
                ? profile with { Options = _existing!.Options }
                : profile;
        }
        return null;
    }

    [RelayCommand]
    private async Task TestAsync()
    {
        if (BuildProfile(out string? error) is not { } profile)
        {
            Report(error!, isError: true);
            return;
        }

        IsBusy = true;
        Report("Connecting…", isError: false);
        try
        {
            var info = await _manager.TestAsync(profile);
            Report($"Connected: {info.ProductName} {info.Version}", isError: false);
        }
        catch (Exception ex)
        {
            Report(ex.Message, isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Save()
    {
        if (BuildProfile(out string? error) is not { } profile)
        {
            Report(error!, isError: true);
            return;
        }
        CloseRequested?.Invoke(profile);
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);

    private void Report(string text, bool isError)
    {
        StatusText = text;
        IsError = isError;
    }
}
