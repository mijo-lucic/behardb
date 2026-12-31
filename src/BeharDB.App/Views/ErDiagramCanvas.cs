using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using BeharDB.App.Services;
using BeharDB.Providers.Abstractions;

namespace BeharDB.App.Views;

/// <summary>
/// Draws an ER diagram: a box for each table with its columns, and a line for each foreign key, from the
/// columns that refer (a crow's foot: many) to those referred to (a bar: one). A table of another schema
/// that a key refers to is a dashed box with only its name.
/// Drag a table to move it and the background to move the view; the wheel scrolls, and with Ctrl it zooms.
/// Click a table to pick out its lines, and double-click it to see its rows.
/// </summary>
public sealed class ErDiagramCanvas : Control
{
    public static readonly StyledProperty<SchemaDiagram?> DiagramProperty =
        AvaloniaProperty.Register<ErDiagramCanvas, SchemaDiagram?>(nameof(Diagram));

    public static readonly DirectProperty<ErDiagramCanvas, double> ZoomProperty =
        AvaloniaProperty.RegisterDirect<ErDiagramCanvas, double>(nameof(Zoom), c => c.Zoom);

    public const double MinZoom = 0.1;
    public const double MaxZoom = 2.5;

    private const double TitleSize = 13;
    private const double TextSize = 12;
    private const double HeaderHeight = 28;
    private const double RowHeight = 20;
    private const double Padding = 10;
    private const double TypeGap = 18;
    private const double BottomPadding = 6;

    private readonly List<Box> _boxes = [];
    private readonly List<Link> _links = [];
    private double _zoom = 1;
    private Vector _offset;
    private bool _fitWhenSized;
    private Box? _selected;
    private Box? _hovered;
    private Box? _dragged;
    private Vector _dragFrom;
    private Point? _panFrom;
    private Vector _panOffset;

    public ErDiagramCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        // A colour scheme or the theme changed: the texts carry their colours, so make them again.
        ActualThemeVariantChanged += (_, _) => Rebuild(keepPlaces: true);
        ResourcesChanged += (_, _) => Rebuild(keepPlaces: true);
    }

    public SchemaDiagram? Diagram
    {
        get => GetValue(DiagramProperty);
        set => SetValue(DiagramProperty, value);
    }

    /// <summary>1 draws the diagram at its own size.</summary>
    public double Zoom
    {
        get => _zoom;
        private set => SetAndRaise(ZoomProperty, ref _zoom, value);
    }

    /// <summary>Raised with the name of a table of the schema that was double-clicked.</summary>
    public event Action<string>? TableOpened;

    /// <summary>The names of the tables, and of other schemas' tables as schema.table, where they are now: for tests.</summary>
    public IReadOnlyDictionary<string, Rect> Places => _boxes.ToDictionary(b => b.Label, b => b.Rect);

    /// <summary>The table whose lines stand out, or null.</summary>
    public string? SelectedTable => _selected?.Label;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DiagramProperty)
        {
            Rebuild(keepPlaces: SameTables(change.OldValue as SchemaDiagram, change.NewValue as SchemaDiagram));
        }
    }

    private static bool SameTables(SchemaDiagram? before, SchemaDiagram? after) =>
        before is not null && after is not null && before.Schema == after.Schema
        && Keys(before).ToHashSet().SetEquals(Keys(after));

    private static IEnumerable<string> Keys(SchemaDiagram diagram) =>
        diagram.Tables.Select(t => t.Name).Concat(diagram.References.Select(r => ExternalKey(diagram, r)).OfType<string>());

    private static string? ExternalKey(SchemaDiagram diagram, DiagramReference reference) =>
        reference.TargetSchema == diagram.Schema ? null : $"{reference.TargetSchema}.{reference.TargetTable}";

    // ---- the model of what is drawn ----

    private sealed class Box(string key, string label, bool external)
    {
        /// <summary>Room for PK and FK before the column names.</summary>
        public double MarkerWidth { get; set; }
        public string Key { get; } = key;
        public string Label { get; } = label;
        public bool External { get; } = external;
        public List<Row> Rows { get; } = [];
        public FormattedText? Title { get; set; }
        public Point Position { get; set; }
        public Size Size { get; set; }
        public Rect Rect => new(Position, Size);

        public double RowY(int row) => row < 0
            ? Position.Y + HeaderHeight / 2
            : Position.Y + HeaderHeight + BottomPadding / 2 + row * RowHeight + RowHeight / 2;
    }

    private sealed record Row(string Name, FormattedText NameText, FormattedText TypeText, FormattedText? Marker);

    /// <param name="FromRow">The first column of the key; -1 for the header.</param>
    private sealed record Link(Box From, int FromRow, Box To, int ToRow);

    private void Rebuild(bool keepPlaces)
    {
        var places = keepPlaces ? _boxes.ToDictionary(b => b.Key, b => b.Position) : [];
        string? selected = keepPlaces ? _selected?.Key : null;
        _boxes.Clear();
        _links.Clear();
        _selected = _hovered = _dragged = null;
        if (Diagram is not { } diagram)
        {
            InvalidateVisual();
            return;
        }

        var text = Brush("BeharTextBrush", Brushes.Black);
        var muted = Brush("BeharTextMutedBrush", Brushes.Gray);
        var accent = Brush("BeharAccentBrush", Brushes.Crimson);
        var font = TextElement.GetFontFamily(this);
        var regular = new Typeface(font);
        var bold = new Typeface(font, weight: FontWeight.SemiBold);

        FormattedText Text(string value, Typeface face, double size, IBrush brush) =>
            new(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush);

        var byKey = new Dictionary<string, Box>();
        var keyColumns = diagram.References.SelectMany(r => r.Columns.Select(c => (r.Table, c))).ToHashSet();
        foreach (var table in diagram.Tables)
        {
            var box = new Box(table.Name, table.Name, external: false) { Title = Text(table.Name, bold, TitleSize, text) };
            foreach (var column in table.Columns)
            {
                bool isKey = keyColumns.Contains((table.Name, column.Name));
                string marker = column.IsPrimaryKey && isKey ? "PK FK" : column.IsPrimaryKey ? "PK" : isKey ? "FK" : "";
                box.Rows.Add(new Row(column.Name,
                    Text(column.Name, column.IsPrimaryKey ? bold : regular, TextSize, text),
                    Text(column.Type + (column.IsNullable ? "" : " not null"), regular, TextSize - 1, muted),
                    marker.Length > 0 ? Text(marker, bold, 9, column.IsPrimaryKey ? accent : muted) : null));
            }
            box.MarkerWidth = Math.Ceiling(box.Rows.Select(r => r.Marker?.Width ?? 0).DefaultIfEmpty(0).Max() + 6);
            double nameWidth = box.Rows.Select(r => r.NameText.Width).DefaultIfEmpty(0).Max();
            double typeWidth = box.Rows.Select(r => r.TypeText.Width).DefaultIfEmpty(0).Max();
            double width = Math.Max(box.Title.Width + 2 * Padding, Padding + box.MarkerWidth + nameWidth + TypeGap + typeWidth + Padding);
            box.Size = new Size(Math.Ceiling(Math.Max(140, width)), HeaderHeight + box.Rows.Count * RowHeight + BottomPadding);
            _boxes.Add(box);
            byKey[box.Key] = box;
        }

        foreach (var reference in diagram.References)
        {
            if (!byKey.TryGetValue(reference.Table, out var from))
            {
                continue;
            }
            string? external = ExternalKey(diagram, reference);
            if (!byKey.TryGetValue(external ?? reference.TargetTable, out var to))
            {
                if (external is null)
                {
                    continue; // a table of this schema that was not read: nothing to draw it to
                }
                to = new Box(external, external, external: true) { Title = Text(external, regular, TitleSize - 1, muted) };
                to.Size = new Size(Math.Ceiling(Math.Max(120, to.Title.Width + 2 * Padding)), HeaderHeight);
                _boxes.Add(to);
                byKey[external] = to;
            }
            int fromRow = from.Rows.FindIndex(r => r.Name == reference.Columns.FirstOrDefault());
            int toRow = to.Rows.FindIndex(r => r.Name == reference.TargetColumns.FirstOrDefault());
            _links.Add(new Link(from, fromRow, to, toRow));
        }

        if (places.Count > 0 && _boxes.All(b => places.ContainsKey(b.Key)))
        {
            foreach (var box in _boxes)
            {
                box.Position = places[box.Key];
            }
            _selected = selected is null ? null : byKey.GetValueOrDefault(selected);
        }
        else
        {
            var positions = DiagramLayout.Arrange(
                _boxes.Select(b => (b.Key, b.Size)).ToList(),
                _links.Select(l => (l.From.Key, l.To.Key)));
            foreach (var box in _boxes)
            {
                box.Position = positions[box.Key];
            }
            FitToView();
        }
        InvalidateVisual();
    }

    private IBrush Brush(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    // ---- view ----

    /// <summary>Shows the whole diagram, at most at its own size.</summary>
    public void FitToView()
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            _fitWhenSized = true;
            return;
        }
        _fitWhenSized = false;
        if (_boxes.Count == 0)
        {
            Zoom = 1;
            _offset = default;
            InvalidateVisual();
            return;
        }
        var world = World();
        double zoom = Math.Clamp(Math.Min(Bounds.Width / world.Width, Bounds.Height / world.Height), MinZoom, 1);
        Zoom = zoom;
        _offset = new Vector(
            (Bounds.Width - world.Width * zoom) / 2 - world.X * zoom,
            Math.Max(0, (Bounds.Height - world.Height * zoom) / 2) - world.Y * zoom);
        InvalidateVisual();
    }

    /// <summary>Back to the diagram's own size, keeping the middle of the view where it is.</summary>
    public void ActualSize() => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), 1 / Zoom);

    public void ZoomIn() => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), 1.25);

    public void ZoomOut() => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), 1 / 1.25);

    private void ZoomAt(Point screen, double factor)
    {
        double zoom = Math.Clamp(Zoom * factor, MinZoom, MaxZoom);
        var world = ToWorld(screen);
        Zoom = zoom;
        _offset = new Vector(screen.X - world.X * zoom, screen.Y - world.Y * zoom);
        InvalidateVisual();
    }

    /// <summary>The boxes with a margin around them.</summary>
    private Rect World()
    {
        var bounds = _boxes.Select(b => b.Rect).Aggregate((a, b) => a.Union(b));
        return bounds.Inflate(DiagramLayout.Margin);
    }

    private Point ToWorld(Point screen) => new((screen.X - _offset.X) / Zoom, (screen.Y - _offset.Y) / Zoom);

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_fitWhenSized)
        {
            FitToView();
        }
    }

    // ---- drawing ----

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brush("BeharSurfaceAppBrush", Brushes.White), new Rect(Bounds.Size));
        using (context.PushTransform(Matrix.CreateScale(Zoom, Zoom) * Matrix.CreateTranslation(_offset)))
        {
            Draw(context);
        }
    }

    private void Draw(DrawingContext context)
    {
        var line = new Pen(Brush("BeharBorderStrongBrush", Brushes.Gray), 1.2);
        var strong = new Pen(Brush("BeharAccentBrush", Brushes.Crimson), 2);
        var focus = _selected ?? _hovered;
        foreach (var link in _links.Where(l => l.From != focus && l.To != focus))
        {
            DrawLink(context, link, line);
        }
        foreach (var link in _links.Where(l => l.From == focus || l.To == focus))
        {
            DrawLink(context, link, strong);
        }

        var raised = Brush("BeharSurfaceRaisedBrush", Brushes.White);
        var panel = Brush("BeharSurfacePanelBrush", Brushes.WhiteSmoke);
        var border = new Pen(Brush("BeharBorderStrongBrush", Brushes.Gray), 1);
        var dashed = new Pen(Brush("BeharBorderStrongBrush", Brushes.Gray), 1, new DashStyle([4, 3], 0));
        var divider = new Pen(Brush("BeharBorderBrush", Brushes.LightGray), 1);
        foreach (var box in _boxes)
        {
            var rect = box.Rect;
            context.DrawRectangle(box.External ? panel : raised, null, rect, 5, 5);
            if (!box.External)
            {
                var header = new Rect(rect.X, rect.Y, rect.Width, HeaderHeight);
                context.DrawRectangle(panel, null, header, 5, 5);
                context.FillRectangle(panel, new Rect(rect.X, rect.Y + HeaderHeight / 2, rect.Width, HeaderHeight / 2));
                context.DrawLine(divider, new Point(rect.X, rect.Y + HeaderHeight), new Point(rect.Right, rect.Y + HeaderHeight));
            }
            context.DrawRectangle(null, box == _selected ? strong : box.External ? dashed : border, rect, 5, 5);
            context.DrawText(box.Title!, new Point(rect.X + Padding, rect.Y + (HeaderHeight - box.Title!.Height) / 2));

            for (int i = 0; i < box.Rows.Count; i++)
            {
                var row = box.Rows[i];
                double y = box.RowY(i);
                if (row.Marker is { } marker)
                {
                    context.DrawText(marker, new Point(rect.X + Padding, y - marker.Height / 2));
                }
                context.DrawText(row.NameText, new Point(rect.X + Padding + box.MarkerWidth, y - row.NameText.Height / 2));
                context.DrawText(row.TypeText, new Point(rect.Right - Padding - row.TypeText.Width, y - row.TypeText.Height / 2));
            }
        }
    }

    /// <summary>
    /// From the side of the referring box that faces the other one, to the facing side of the box referred to.
    /// Boxes above each other, and a table that refers to itself, get a loop out to the right.
    /// </summary>
    private static void DrawLink(DrawingContext context, Link link, IPen pen)
    {
        Rect from = link.From.Rect, to = link.To.Rect;
        double fromY = link.From.RowY(link.FromRow), toY = link.To.RowY(link.ToRow);
        double fromX, toX, fromDirection, toDirection;
        if (link.From != link.To && to.Right + 24 <= from.Left)
        {
            (fromX, fromDirection, toX, toDirection) = (from.Left, -1, to.Right, 1);
        }
        else if (link.From != link.To && from.Right + 24 <= to.Left)
        {
            (fromX, fromDirection, toX, toDirection) = (from.Right, 1, to.Left, -1);
        }
        else
        {
            (fromX, fromDirection, toX, toDirection) = (from.Right, 1, to.Right, 1);
        }

        var start = new Point(fromX, fromY);
        var end = new Point(toX, toY);
        double reach = Math.Max(36, Math.Abs(toX - fromX) / 2);
        if (fromDirection == toDirection)
        {
            reach = Math.Max(48, Math.Abs(toX - fromX) + 36);
        }
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            // The curve starts after the crow's foot and ends after the bar, so they stay straight.
            g.BeginFigure(start + new Vector(fromDirection * 12, 0), false);
            g.CubicBezierTo(
                start + new Vector(fromDirection * reach, 0),
                end + new Vector(toDirection * (fromDirection == toDirection ? reach - Math.Abs(toX - fromX) : reach), 0),
                end + new Vector(toDirection * 10, 0));
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);

        // Many: a crow's foot at the referring columns.
        var toe = start + new Vector(fromDirection * 12, 0);
        context.DrawLine(pen, toe, start + new Vector(0, -5));
        context.DrawLine(pen, toe, start);
        context.DrawLine(pen, toe, start + new Vector(0, 5));
        // One: a bar near the columns referred to.
        var bar = end + new Vector(toDirection * 6, 0);
        context.DrawLine(pen, end, end + new Vector(toDirection * 10, 0));
        context.DrawLine(pen, bar + new Vector(0, -5), bar + new Vector(0, 5));
    }

    // ---- pointer ----

    private Box? BoxAt(Point screen)
    {
        var world = ToWorld(screen);
        return _boxes.LastOrDefault(b => b.Rect.Contains(world));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }
        Focus();
        var box = BoxAt(point.Position);
        _selected = box;
        if (box is not null)
        {
            if (e.ClickCount == 2 && !box.External)
            {
                TableOpened?.Invoke(box.Key);
                e.Handled = true;
                InvalidateVisual();
                return;
            }
            // Drawn last, so it is on top of what it is dragged over.
            _boxes.Remove(box);
            _boxes.Add(box);
            _dragged = box;
            _dragFrom = ToWorld(point.Position) - box.Position;
        }
        else
        {
            _panFrom = point.Position;
            _panOffset = _offset;
        }
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        if (_dragged is { } box)
        {
            box.Position = ToWorld(position) - _dragFrom;
            InvalidateVisual();
        }
        else if (_panFrom is { } from)
        {
            _offset = _panOffset + (position - from);
            InvalidateVisual();
        }
        else if (BoxAt(position) is var hovered && hovered != _hovered)
        {
            _hovered = hovered;
            Cursor = hovered is null ? Cursor.Default : new Cursor(StandardCursorType.Hand);
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragged = null;
        _panFrom = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hovered is not null)
        {
            _hovered = null;
            InvalidateVisual();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
        {
            ZoomAt(e.GetPosition(this), Math.Pow(1.15, e.Delta.Y));
        }
        else
        {
            var delta = e.Delta * 60;
            if ((e.KeyModifiers & KeyModifiers.Shift) != 0 && delta.X == 0)
            {
                delta = new Vector(delta.Y, 0);
            }
            _offset += delta;
            InvalidateVisual();
        }
        e.Handled = true;
    }

    // ---- image ----

    /// <summary>The whole diagram as a PNG at its own size, or smaller when that would be too large.</summary>
    public void SaveImage(string path)
    {
        if (_boxes.Count == 0)
        {
            return;
        }
        var world = World();
        double scale = Math.Min(1, 12000 / Math.Max(world.Width, world.Height));
        var size = new PixelSize((int)Math.Ceiling(world.Width * scale), (int)Math.Ceiling(world.Height * scale));
        using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.FillRectangle(Brush("BeharSurfaceAppBrush", Brushes.White), new Rect(0, 0, size.Width, size.Height));
            using (context.PushTransform(Matrix.CreateTranslation(-world.X, -world.Y) * Matrix.CreateScale(scale, scale)))
            {
                Draw(context);
            }
        }
        bitmap.Save(path, new PngBitmapEncoderOptions());
    }
}
