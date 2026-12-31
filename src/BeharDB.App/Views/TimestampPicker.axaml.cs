using System;
using Avalonia.Controls;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

public partial class TimestampPicker : UserControl
{
    public TimestampPicker() => InitializeComponent();

    internal static void Show(Control anchor, TimestampValue initial, Action<string> commit)
    {
        var picker = new TimestampPicker();
        var flyout = new Flyout { Content = picker };
        var day = picker.Day;
        var clock = picker.Clock;
        if (initial.Zone.Trim() is "+00" or "+00:00" or "Z" or "z")
        {
            picker.TimeLabel.Text = "Time (UTC)";
        }
        if (initial.Value is { } value)
        {
            day.DisplayDate = value.Date;
            day.SelectedDate = value.Date;
            clock.SelectedTime = new TimeSpan(value.Hour, value.Minute, value.Second);
        }
        else
        {
            clock.SelectedTime = TimeSpan.Zero;
        }

        string? Selection() => day.SelectedDate is { } date && clock.SelectedTime is { } time
            ? initial.Format(date, time) : null;

        void UpdatePreview()
        {
            var text = Selection();
            picker.Preview.Text = text ?? "Choose a date";
            picker.Apply.IsEnabled = text is not null;
        }

        var original = Selection();
        UpdatePreview();
        day.SelectedDatesChanged += (_, _) => UpdatePreview();
        clock.SelectedTimeChanged += (_, _) => UpdatePreview();
        picker.Cancel.Click += (_, _) => flyout.Hide();
        picker.Apply.Click += (_, _) =>
        {
            if (Selection() is { } text && text != original)
            {
                commit(text);
            }
            flyout.Hide();
        };
        flyout.ShowAt(anchor);
        day.Focus();
    }
}
