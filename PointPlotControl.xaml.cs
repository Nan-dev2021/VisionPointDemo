using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace 视觉点位展示;

public partial class PointPlotControl : UserControl
{
    private const double Padding = 30;
    private const double PointRadius = 4;
    private const double MinScale = 0.05;
    private const double MaxScale = 100;
    private const double ZoomFactor = 1.15;

    private readonly List<PointSeries> _seriesList = new();
    private readonly List<PointItem> _allPoints = new();
    private readonly List<VisualPoint> _visualPoints = new();

    private readonly Brush[] _seriesBrushes =
    {
        Brushes.Red, Brushes.DodgerBlue, Brushes.SeaGreen, Brushes.OrangeRed,
        Brushes.MediumPurple, Brushes.DeepPink, Brushes.Teal, Brushes.Goldenrod
    };

    private Point _panOrigin;
    private Vector _panOffset;
    private bool _isPanning;
    private double _scale = 1.0;
    private bool _viewInitialized;
    private PointItem? _selectedPoint;
    private bool _suspendAutoFit;

    public PointPlotControl()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Redraw();
    }

    public string PointData
    {
        get => InputTextBox.Text;
        set
        {
            InputTextBox.Text = value ?? string.Empty;
            SetSeries(new[] { InputTextBox.Text });
        }
    }

    public void SetSeries(IEnumerable<string> seriesTexts)
    {
        _seriesList.Clear();

        var index = 0;
        foreach (var text in seriesTexts)
        {
            var points = ParsePoints(text).ToList();
            if (points.Count == 0) continue;
            _seriesList.Add(new PointSeries($"组{index + 1}", points, _seriesBrushes[index % _seriesBrushes.Length]));
            index++;
        }

        _allPoints.Clear();
        _allPoints.AddRange(_seriesList.SelectMany(s => s.Points));
        _selectedPoint = null;
        UpdateOverlay();
        FitToView();
        Redraw();
    }

    private void UserControl_Loaded(object sender, RoutedEventArgs e)
    {
        if (_seriesList.Count == 0 && !string.IsNullOrWhiteSpace(InputTextBox.Text))
        {
            SetSeries(new[] { InputTextBox.Text });
        }
    }

    private void InputTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        SetSeries(new[] { InputTextBox.Text });
        e.Handled = true;
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        InputTextBox.Clear();
        _seriesList.Clear();
        _allPoints.Clear();
        _visualPoints.Clear();
        _selectedPoint = null;
        _scale = 1;
        _panOffset = new Vector();
        _viewInitialized = false;
        UpdateOverlay();
        PlotCanvas.Children.Clear();
    }

    private void FitButton_Click(object sender, RoutedEventArgs e)
    {
        FitToView();
        Redraw();
    }

    private void PlotCanvas_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_allPoints.Count == 0) return;

        var mouse = e.GetPosition(PlotCanvas);
        var worldBefore = ScreenToWorld(mouse);
        var factor = e.Delta > 0 ? ZoomFactor : 1.0 / ZoomFactor;
        var newScale = Clamp(_scale * factor, MinScale, MaxScale);
        if (Math.Abs(newScale - _scale) < double.Epsilon) return;

        _scale = newScale;
        var screenAfter = WorldToScreen(worldBefore);
        _panOffset += mouse - screenAfter;
        _viewInitialized = true;
        Redraw();
    }

    private void PlotCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(PlotCanvas);
        var hit = HitTestPoint(pos);
        if (hit is not null)
        {
            _selectedPoint = hit;
            UpdateOverlay();
            Redraw();
            return;
        }

        _isPanning = true;
        _panOrigin = pos;
        PlotCanvas.CaptureMouse();
    }

    private void PlotCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning || e.LeftButton != MouseButtonState.Pressed) return;
        var current = e.GetPosition(PlotCanvas);
        _panOffset += current - _panOrigin;
        _panOrigin = current;
        _viewInitialized = true;
        Redraw();
    }

    private void PlotCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning) return;
        _isPanning = false;
        PlotCanvas.ReleaseMouseCapture();
    }

    private void PlotCanvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _selectedPoint = null;
        UpdateOverlay();
        Redraw();
    }

    private void Redraw()
    {
        PlotCanvas.Children.Clear();
        _visualPoints.Clear();

        if (_allPoints.Count == 0)
        {
            DrawAxesOnly();
            return;
        }

        DrawGridAndAxes();
        DrawSeries();
        DrawSelectedTooltip();
    }

    private void DrawAxesOnly()
    {
        DrawGridLine(0, true, false);
        DrawGridLine(0, false, false);
    }

    private void DrawGridAndAxes()
    {
        var bounds = GetWorldBounds();
        var majorStepX = ChooseNiceStep(bounds.Width);
        var majorStepY = ChooseNiceStep(bounds.Height);

        var startX = Math.Floor(bounds.MinX / majorStepX) * majorStepX;
        var startY = Math.Floor(bounds.MinY / majorStepY) * majorStepY;

        for (var x = startX; x <= bounds.MaxX; x += majorStepX)
        {
            DrawGridLine(x, true, Math.Abs(x) < majorStepX * 0.5);
            DrawAxisLabel(x, true);
        }

        for (var y = startY; y <= bounds.MaxY; y += majorStepY)
        {
            DrawGridLine(y, false, Math.Abs(y) < majorStepY * 0.5);
            DrawAxisLabel(y, false);
        }
    }

    private void DrawSeries()
    {
        foreach (var series in _seriesList)
        {
            foreach (var p in series.Points)
            {
                var screen = WorldToScreen(new Point(p.X, p.Y));
                if (!IsVisible(screen)) continue;

                var isSelected = _selectedPoint is not null && ReferenceEquals(_selectedPoint, p);
                var radius = isSelected ? PointRadius * 2 : PointRadius;
                var color = series.Brush;

                var ellipse = new Ellipse
                {
                    Width = radius * 2,
                    Height = radius * 2,
                    Fill = isSelected ? Brushes.Gold : color,
                    Stroke = Brushes.White,
                    StrokeThickness = 1,
                    ToolTip = $"{p.Index}: {p.X:F3}, {p.Y:F3}"
                };
                Canvas.SetLeft(ellipse, screen.X - radius);
                Canvas.SetTop(ellipse, screen.Y - radius);
                PlotCanvas.Children.Add(ellipse);

                var label = new TextBlock
                {
                    Text = p.Index.ToString(CultureInfo.InvariantCulture),
                    Foreground = color,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold
                };
                Canvas.SetLeft(label, screen.X + 6);
                Canvas.SetTop(label, screen.Y - 10);
                PlotCanvas.Children.Add(label);

                _visualPoints.Add(new VisualPoint(p, screen, radius + 4));
            }
        }
    }

    private void DrawSelectedTooltip()
    {
        if (_selectedPoint is null) return;
        var screen = WorldToScreen(new Point(_selectedPoint.X, _selectedPoint.Y));
        var tip = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)),
            BorderBrush = Brushes.DodgerBlue,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6),
            Child = new TextBlock
            {
                Text = $"序号: {_selectedPoint.Index}\nX: {_selectedPoint.X:F3}\nY: {_selectedPoint.Y:F3}",
                Foreground = Brushes.Black
            }
        };
        Canvas.SetLeft(tip, Math.Min(screen.X + 12, Math.Max(0, PlotCanvas.ActualWidth - 140)));
        Canvas.SetTop(tip, Math.Max(0, screen.Y - 40));
        PlotCanvas.Children.Add(tip);
    }

    private void DrawGridLine(double worldValue, bool vertical, bool isAxis)
    {
        var pen = new Pen(isAxis ? Brushes.Black : new SolidColorBrush(Color.FromRgb(220, 220, 220)), isAxis ? 1.5 : 1);
        var dash = isAxis ? null : new DoubleCollection { 2, 4 };
        if (dash is not null) pen.DashStyle = new DashStyle(dash, 0);

        if (vertical)
        {
            var x = WorldToScreen(new Point(worldValue, 0)).X;
            var line = new Line { X1 = x, X2 = x, Y1 = 0, Y2 = PlotCanvas.ActualHeight, Stroke = pen.Brush, StrokeThickness = pen.Thickness, StrokeDashArray = pen.DashStyle?.Dashes };
            PlotCanvas.Children.Add(line);
        }
        else
        {
            var y = WorldToScreen(new Point(0, worldValue)).Y;
            var line = new Line { X1 = 0, X2 = PlotCanvas.ActualWidth, Y1 = y, Y2 = y, Stroke = pen.Brush, StrokeThickness = pen.Thickness, StrokeDashArray = pen.DashStyle?.Dashes };
            PlotCanvas.Children.Add(line);
        }
    }

    private void DrawAxisLabel(double worldValue, bool vertical)
    {
        if (vertical)
        {
            var x = WorldToScreen(new Point(worldValue, 0)).X;
            var tb = new TextBlock
            {
                Text = worldValue.ToString("0.##", CultureInfo.InvariantCulture),
                FontSize = 10,
                Foreground = Brushes.Gray,
                Background = Brushes.White
            };
            Canvas.SetLeft(tb, x + 2);
            Canvas.SetTop(tb, 2);
            PlotCanvas.Children.Add(tb);
        }
        else
        {
            var y = WorldToScreen(new Point(0, worldValue)).Y;
            var tb = new TextBlock
            {
                Text = worldValue.ToString("0.##", CultureInfo.InvariantCulture),
                FontSize = 10,
                Foreground = Brushes.Gray,
                Background = Brushes.White
            };
            Canvas.SetLeft(tb, 2);
            Canvas.SetTop(tb, y + 2);
            PlotCanvas.Children.Add(tb);
        }
    }

    private void UpdateOverlay()
    {
        InfoTextBlock.Text = $"点数：{_allPoints.Count}  组数：{_seriesList.Count}  缩放：{_scale:F2}x";
        if (_allPoints.Count > 0)
        {
            var b = GetWorldBounds();
            RangeTextBlock.Text = $"范围：X[{b.MinX:F2}, {b.MaxX:F2}]  Y[{b.MinY:F2}, {b.MaxY:F2}]";
        }
        else
        {
            RangeTextBlock.Text = "范围：--";
        }

        SelectedTextBlock.Text = _selectedPoint is null
            ? "选中点：无"
            : $"选中点：{_selectedPoint.Index}   X={_selectedPoint.X:F3}   Y={_selectedPoint.Y:F3}";
    }

    private void FitToView()
    {
        if (_allPoints.Count == 0)
        {
            _scale = 1;
            _panOffset = new Vector();
            _viewInitialized = false;
            UpdateOverlay();
            return;
        }

        var bounds = GetWorldBounds();
        var w = Math.Max(1, PlotCanvas.ActualWidth - Padding * 2);
        var h = Math.Max(1, PlotCanvas.ActualHeight - Padding * 2);
        var sx = w / Math.Max(1e-6, bounds.Width);
        var sy = h / Math.Max(1e-6, bounds.Height);
        _scale = Clamp(Math.Min(sx, sy), MinScale, MaxScale);

        var centerWorld = new Point((bounds.MinX + bounds.MaxX) / 2, (bounds.MinY + bounds.MaxY) / 2);
        var centerScreen = new Point(PlotCanvas.ActualWidth / 2, PlotCanvas.ActualHeight / 2);
        _panOffset = centerScreen - new Vector(centerWorld.X * _scale, -centerWorld.Y * _scale);
        _viewInitialized = true;
        UpdateOverlay();
    }

    private Point WorldToScreen(Point world)
        => new(world.X * _scale + _panOffset.X, -world.Y * _scale + _panOffset.Y);

    private Point ScreenToWorld(Point screen)
        => new((screen.X - _panOffset.X) / _scale, -(screen.Y - _panOffset.Y) / _scale);

    private bool IsVisible(Point screen)
        => screen.X >= -100 && screen.X <= PlotCanvas.ActualWidth + 100 && screen.Y >= -100 && screen.Y <= PlotCanvas.ActualHeight + 100;

    private PointItem? HitTestPoint(Point screen)
    {
        foreach (var vp in _visualPoints)
        {
            if ((vp.ScreenPoint - screen).Length <= vp.HitRadius) return vp.Item;
        }
        return null;
    }

    private static IEnumerable<PointItem> ParsePoints(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) yield break;

        var items = input.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var item in items)
        {
            var parts = item.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2) continue;
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)) continue;
            var xy = parts[1].Split(',', 2, StringSplitOptions.TrimEntries);
            if (xy.Length != 2) continue;
            if (!double.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)) continue;
            if (!double.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)) continue;
            yield return new PointItem(index, x, y);
        }
    }

    private WorldBounds GetWorldBounds()
    {
        if (_allPoints.Count == 0) return new WorldBounds(0, 1, 0, 1);
        var minX = _allPoints.Min(p => p.X);
        var maxX = _allPoints.Max(p => p.X);
        var minY = _allPoints.Min(p => p.Y);
        var maxY = _allPoints.Max(p => p.Y);
        return new WorldBounds(minX, maxX, minY, maxY);
    }

    private void ToggleFitIfNeeded()
    {
        if (!_viewInitialized) FitToView();
    }

    private static double ChooseNiceStep(double range)
    {
        if (range <= 0) return 1;
        var raw = range / 8.0;
        var exp = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var f = raw / exp;
        var nice = f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10;
        return nice * exp;
    }

    private static double Clamp(double value, double min, double max)
        => Math.Max(min, Math.Min(max, value));

    private sealed record PointItem(int Index, double X, double Y);
    private sealed record PointSeries(string Name, IReadOnlyList<PointItem> Points, Brush Brush);
    private sealed record VisualPoint(PointItem Item, Point ScreenPoint, double HitRadius);
    private sealed record WorldBounds(double MinX, double MaxX, double MinY, double MaxY)
    {
        public double Width => Math.Max(0.000001, MaxX - MinX);
        public double Height => Math.Max(0.000001, MaxY - MinY);
    }
}
