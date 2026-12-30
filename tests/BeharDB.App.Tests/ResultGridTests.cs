using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BeharDB.App.Services;
using BeharDB.App.ViewModels;
using BeharDB.App.Views;
using BeharDB.Providers.Abstractions;

namespace BeharDB.App.Tests;

/// <summary>How the grid of rows is drawn: Themes/ResultGrid.axaml must win over the theme of the DataGrid package.</summary>
[Collection(AvaloniaTestCollection.Name)]
public class ResultGridTests(AvaloniaTestSession avalonia)
{
    private static readonly string OutputDirectory = Path.Combine(AppContext.BaseDirectory, "screenshots");

    public static TheoryData<string, string> Appearances()
    {
        var data = new TheoryData<string, string>();
        foreach (var scheme in ColorSchemes.All)
        {
            data.Add(scheme.Id, ThemeModes.Light);
            data.Add(scheme.Id, ThemeModes.Dark);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Appearances))]
    public Task A_selected_row_has_the_pale_accent_and_rows_are_compact(string scheme, string mode) => avalonia.Session.Dispatch(() =>
    {
        var app = Application.Current!;
        var window = new Window { Width = 1000, Height = 360, Content = new ResultSetView { DataContext = Visits() } };
        try
        {
            AppTheme.Apply(app, mode, ColorSchemes.Find(scheme));
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var rows = window.GetVisualDescendants().OfType<DataGridRow>().OrderBy(r => r.Bounds.Y).ToList();
            var point = rows[1].TranslatePoint(new Point(40, 12), window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            // The pointer goes on to another row, to show that one as well.
            window.MouseMove(rows[4].TranslatePoint(new Point(40, 12), window)!.Value);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(Brush("BeharAccentSubtleBrush"), Fill(rows[1]));
            Assert.Equal(Brush("BeharSurfacePanelBrush"), Fill(rows[4]));
            Assert.All(rows, r => Assert.InRange(r.Bounds.Height, 24, 25)); // the grid line may add one
            var cells = rows[1].GetVisualDescendants().OfType<DataGridCell>().OrderBy(c => c.Bounds.X).ToList();
            Assert.All(cells, c => Assert.Equal(12, c.FontSize));
            Assert.Equal(Brush("BeharTextBrush"), ((ISolidColorBrush)cells[0].Foreground!).Color);
            Assert.Equal(
                [HorizontalAlignment.Stretch, HorizontalAlignment.Stretch, HorizontalAlignment.Right, HorizontalAlignment.Stretch],
                cells.Take(4).Select(c => c.GetVisualDescendants().OfType<TextBlock>().Single().HorizontalAlignment));
            // The name of a number column ends where its numbers end.
            var name = window.GetVisualDescendants().OfType<DataGridColumnHeader>().Single(h => Equals(h.Content, "samples"))
                .GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "samples");
            Assert.Equal(RightEdge(cells[2].GetVisualDescendants().OfType<TextBlock>().Single()), RightEdge(name), 1.5);

            Directory.CreateDirectory(OutputDirectory);
            window.CaptureRenderedFrame()!.Save(Path.Combine(OutputDirectory, $"grid-{scheme}-{mode}.png"));
        }
        finally
        {
            window.Close();
            AppTheme.Apply(app, ThemeModes.Light, ColorSchemes.Default);
        }
        return true;

        double RightEdge(Visual visual) => visual.TranslatePoint(new Point(visual.Bounds.Width, 0), window)!.Value.X;

        Color Brush(string key)
        {
            Assert.True(app.TryGetResource(key, mode == ThemeModes.Dark ? ThemeVariant.Dark : ThemeVariant.Light, out var value));
            return ((ISolidColorBrush)value!).Color;
        }
    }, CancellationToken.None);

    private static Color Fill(DataGridRow row)
    {
        var ground = row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Rectangle>().Single(r => r.Name == "BackgroundRectangle");
        Assert.Equal(1, ground.Opacity);
        return ((ISolidColorBrush)ground.Fill!).Color;
    }

    /// <summary>Rows that are mostly identifiers, the hardest case for a font.</summary>
    private static ResultSetViewModel Visits()
    {
        var result = new ResultSetViewModel("Result 1",
        [
            new ColumnInfo("id", "uuid", typeof(Guid)), new ColumnInfo("facility_id", "uuid", typeof(Guid)),
            new ColumnInfo("samples", "integer", typeof(int)), new ColumnInfo("status", "text", typeof(string)),
        ]);
        var random = new Random(1);
        result.AddRows(Enumerable.Range(0, 40).Select(i => new object?[]
        {
            NextGuid(), NextGuid(), random.Next(1, 5000), i % 4 == 2 ? null : "received -> tested",
        }).ToList(), 1000);
        return result;

        Guid NextGuid()
        {
            var bytes = new byte[16];
            random.NextBytes(bytes);
            return new Guid(bytes);
        }
    }
}
