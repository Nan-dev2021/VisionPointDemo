using System.Globalization;
using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace 视觉点位展示;

public partial class PointPlotControl : UserControl
{
    private const double CanvasPadding = 30;
    private const double DefaultGridStepX = 100;
    private const double DefaultGridStepY = 100;
    private const double DefaultPointRadius = 4;
    private const double MinScale = 0.05;
    private const double MaxScale = 100;
    private const double ZoomFactor = 1.15;

    private readonly List<PointSeries> _seriesList = new();
    private readonly List<PointItem> _allPoints = new();
    private readonly List<VisualPoint> _visualPoints = new();
    private readonly List<PointItem> _linePoints = new();

    private readonly Brush[] _seriesBrushes =
    {
        Brushes.Red, Brushes.DodgerBlue, Brushes.SeaGreen, Brushes.OrangeRed,
        Brushes.MediumPurple, Brushes.DeepPink, Brushes.Teal, Brushes.Goldenrod
    };

    private Point _panOrigin;
    private Vector _panOffset;
    private bool _isPanning;
    private double _scale = 1.0;
    private PointItem? _selectedPoint;
    private double _gridStepX = DefaultGridStepX;
    private double _gridStepY = DefaultGridStepY;
    private double _pointRadius = DefaultPointRadius;
    private bool _linePanelVisible;
    private bool _showLineSegments = true;
    // timers for debounce auto-apply behavior
    private readonly DispatcherTimer _settingsTimer;
    private readonly DispatcherTimer _inputTimer;

    private void SyncLineToggleButton()
    {
        if (EnableLineToggleButton is not null)
        {
            EnableLineToggleButton.Content = _showLineSegments ? "隐藏线段" : "显示线段";
        }
    }

    public PointPlotControl()
    {
        // initialize timers early to avoid TextChanged firing during InitializeComponent
        _settingsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _settingsTimer.Tick += (_, _) => { _settingsTimer.Stop(); ApplyGridAndPointSettings(); };
        _inputTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _inputTimer.Tick += (_, _) => { _inputTimer.Stop(); TryRefreshFromInput(); };

        InitializeComponent();
        SizeChanged += (_, _) => Redraw();
        Loaded += (_, _) => SyncLineToggleButton();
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

    public double GridStepX
    {
        get => _gridStepX;
        set
        {
            _gridStepX = Math.Max(1, value);
            GridStepXTextBox.Text = _gridStepX.ToString(CultureInfo.InvariantCulture);
            Redraw();
        }
    }

    public double GridStepY
    {
        get => _gridStepY;
        set
        {
            _gridStepY = Math.Max(1, value);
            GridStepYTextBox.Text = _gridStepY.ToString(CultureInfo.InvariantCulture);
            Redraw();
        }
    }

    public double PointRadius
    {
        get => _pointRadius;
        set
        {
            _pointRadius = Math.Max(1, value);
            PointSizeTextBox.Text = _pointRadius.ToString(CultureInfo.InvariantCulture);
            Redraw();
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
        _linePoints.Clear();
        UpdateLinePanel();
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

    // Refresh button removed; auto-refresh is handled by TextChanged debounce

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
        _linePoints.Clear();
        _selectedPoint = null;
        _scale = 1;
        _panOffset = new Vector();
        UpdateLinePanel();
        UpdateOverlay();
        PlotCanvas.Children.Clear();
    }

    private void GridSetting_LostFocus(object sender, RoutedEventArgs e) => ApplyGridAndPointSettings();
    private void GridSetting_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyGridAndPointSettings();
        e.Handled = true;
    }

    // Debounced auto-apply when numeric setting text changes
    private void GridSetting_TextChanged(object sender, TextChangedEventArgs e)
    {
        // restart debounce timer (guard in case called before timers initialized)
        if (_settingsTimer is null) return;
        _settingsTimer.Stop();
        _settingsTimer.Start();
    }

    // Debounced auto-refresh when input text changes and contains valid points
    private void InputTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_inputTimer is null) return;
        _inputTimer.Stop();
        _inputTimer.Start();
    }

    private void TryRefreshFromInput()
    {
        var pts = ParsePoints(InputTextBox.Text).ToList();
        if (pts.Count > 0)
        {
            SetSeries(new[] { InputTextBox.Text });
        }
    }

    private void ApplyGridAndPointSettings()
    {
        if (double.TryParse(GridStepXTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var stepX)) _gridStepX = Math.Max(1, stepX);
        GridStepXTextBox.Text = _gridStepX.ToString(CultureInfo.InvariantCulture);
        if (double.TryParse(GridStepYTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var stepY)) _gridStepY = Math.Max(1, stepY);
        GridStepYTextBox.Text = _gridStepY.ToString(CultureInfo.InvariantCulture);
        if (double.TryParse(PointSizeTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var radius)) _pointRadius = Math.Max(1, radius);
        PointSizeTextBox.Text = _pointRadius.ToString(CultureInfo.InvariantCulture);
        Redraw();
    }

    private void FitButton_Click(object sender, RoutedEventArgs e)
    {
        FitToView();
        Redraw();
    }

    private void ToggleLinePanel_Click(object sender, RoutedEventArgs e)
    {
        _linePanelVisible = !_linePanelVisible;
        LinePanelColumn.Width = _linePanelVisible ? new GridLength(300) : new GridLength(0);
    }

    private void EnableLineToggle_Click(object sender, RoutedEventArgs e)
    {
        _showLineSegments = !_showLineSegments;
        SyncLineToggleButton();
        Redraw();
    }

    private void AddSelectedPointToEnd_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPoint is null)
        {
            MessageBox.Show("请先在主画布中选中一个点。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        AddLinePoint(_selectedPoint, null);
    }

    private void AddSelectedPointAfter_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPoint is null)
        {
            MessageBox.Show("请先在主画布中选中一个点。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var anchor = LinePointListBox.SelectedItem as LinePointViewItem;
        AddLinePoint(_selectedPoint, anchor?.Point);
    }

    private void AddAllPoints_Click(object sender, RoutedEventArgs e)
    {
        _linePoints.Clear();
        _linePoints.AddRange(_allPoints);
        UpdateLinePanel();
        Redraw();
    }

    private void MoveLinePointUp_Click(object sender, RoutedEventArgs e) => MoveSelectedLinePoint(-1);
    private void MoveLinePointDown_Click(object sender, RoutedEventArgs e) => MoveSelectedLinePoint(1);
    private void RemoveLinePoint_Click(object sender, RoutedEventArgs e) => RemoveSelectedLinePoint();

    private void ClearAllLinePoints_Click(object sender, RoutedEventArgs e)
    {
        _linePoints.Clear();
        UpdateLinePanel();
        Redraw();
    }

    private void LinePointListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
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
        _panOffset += (Vector)(mouse - screenAfter);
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
        _panOffset += (Vector)(current - _panOrigin);
        _panOrigin = current;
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
        if (PlotCanvas is null) return;
        PlotCanvas.Children.Clear();
        _visualPoints.Clear();

        if (_allPoints.Count == 0)
        {
            DrawAxesOnly();
            return;
        }

        DrawGridAndAxes();
        if (_showLineSegments)
        {
            DrawLineSegments();
        }
        DrawLinePoints();
        DrawSeriesPoints();
        DrawSelectedTooltip();
    }

    private void FitToView()
    {
        if (_allPoints.Count == 0 || PlotCanvas is null)
        {
            _scale = 1;
            _panOffset = new Vector();
            UpdateOverlay();
            return;
        }

        var bounds = GetWorldBounds();
        var width = Math.Max(1, PlotCanvas.ActualWidth - CanvasPadding * 2);
        var height = Math.Max(1, PlotCanvas.ActualHeight - CanvasPadding * 2);

        var sx = width / Math.Max(1e-6, bounds.Width);
        var sy = height / Math.Max(1e-6, bounds.Height);
        _scale = Clamp(Math.Min(sx, sy), MinScale, MaxScale);

        var centerWorld = new Point((bounds.MinX + bounds.MaxX) / 2, (bounds.MinY + bounds.MaxY) / 2);
        var centerScreen = new Point(PlotCanvas.ActualWidth / 2, PlotCanvas.ActualHeight / 2);
        _panOffset = (Vector)centerScreen - new Vector(centerWorld.X * _scale, -centerWorld.Y * _scale);
        UpdateOverlay();
    }

    private void DrawAxesOnly()
    {
        DrawGridLine(0, true, false);
        DrawGridLine(0, false, false);
    }

    private void DrawGridAndAxes()
    {
        var bounds = GetWorldBounds();
        var majorStepX = Math.Max(1, _gridStepX);
        var majorStepY = Math.Max(1, _gridStepY);
        var startX = Math.Floor(bounds.MinX / majorStepX) * majorStepX;
        var startY = Math.Floor(bounds.MinY / majorStepY) * majorStepY;
        for (var x = startX; x <= bounds.MaxX + majorStepX; x += majorStepX)
        {
            DrawGridLine(x, true, Math.Abs(x) < majorStepX * 0.5);
            DrawAxisLabel(x, true);
        }
        for (var y = startY; y <= bounds.MaxY + majorStepY; y += majorStepY)
        {
            DrawGridLine(y, false, Math.Abs(y) < majorStepY * 0.5);
            DrawAxisLabel(y, false);
        }
    }

    private void DrawLineSegments()
    {
        if (_linePoints.Count < 2) return;
        for (var i = 1; i < _linePoints.Count; i++)
        {
            var p1 = WorldToScreen(new Point(_linePoints[i - 1].X, _linePoints[i - 1].Y));
            var p2 = WorldToScreen(new Point(_linePoints[i].X, _linePoints[i].Y));
            if (!IsPointVisible(p1) && !IsPointVisible(p2)) continue;
            PlotCanvas.Children.Add(new Line
            {
                X1 = p1.X,
                Y1 = p1.Y,
                X2 = p2.X,
                Y2 = p2.Y,
                Stroke = Brushes.DodgerBlue,
                StrokeThickness = 2,
                Opacity = 0.75
            });
        }
    }

    private void DrawLinePoints()
    {
        for (var i = 0; i < _linePoints.Count; i++)
        {
            var p = _linePoints[i];
            var screen = WorldToScreen(new Point(p.X, p.Y));
            if (!IsPointVisible(screen)) continue;
            var ellipse = new Ellipse
            {
                Width = _pointRadius * 1.4 * 2,
                Height = _pointRadius * 1.4 * 2,
                Fill = Brushes.Transparent,
                Stroke = Brushes.OrangeRed,
                StrokeThickness = 2,
                ToolTip = $"线段点[{i}] {p.Index}: {p.X:F3}, {p.Y:F3}"
            };
            Canvas.SetLeft(ellipse, screen.X - _pointRadius * 1.4);
            Canvas.SetTop(ellipse, screen.Y - _pointRadius * 1.4);
            PlotCanvas.Children.Add(ellipse);
        }
    }

    private void DrawSeriesPoints()
    {
        foreach (var series in _seriesList)
        {
            foreach (var p in series.Points)
            {
                var screen = WorldToScreen(new Point(p.X, p.Y));
                if (!IsPointVisible(screen)) continue;
                var isSelected = _selectedPoint is not null && ReferenceEquals(_selectedPoint, p);
                var isLineSelected = _linePoints.Contains(p);
                var radius = isSelected ? _pointRadius * 1.6 : _pointRadius;
                var color = series.Brush;
                var ellipse = new Ellipse
                {
                    Width = radius * 2,
                    Height = radius * 2,
                    Fill = isSelected ? Brushes.Gold : color,
                    Stroke = isLineSelected ? Brushes.OrangeRed : Brushes.White,
                    StrokeThickness = isLineSelected ? 2 : 1,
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
        if (PlotCanvas is null || _selectedPoint is null) return;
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
        var brush = isAxis ? Brushes.Black : new SolidColorBrush(Color.FromRgb(220, 220, 220));
        var thickness = isAxis ? 1.5 : 1;
        var dashArray = isAxis ? null : new DoubleCollection { 2, 4 };
        if (vertical)
        {
            var x = WorldToScreen(new Point(worldValue, 0)).X;
            PlotCanvas.Children.Add(new Line
            {
                X1 = x,
                X2 = x,
                Y1 = 0,
                Y2 = PlotCanvas.ActualHeight,
                Stroke = brush,
                StrokeThickness = thickness,
                StrokeDashArray = dashArray
            });
        }
        else
        {
            var y = WorldToScreen(new Point(0, worldValue)).Y;
            PlotCanvas.Children.Add(new Line
            {
                X1 = 0,
                X2 = PlotCanvas.ActualWidth,
                Y1 = y,
                Y2 = y,
                Stroke = brush,
                StrokeThickness = thickness,
                StrokeDashArray = dashArray
            });
        }
    }

    private void DrawAxisLabel(double worldValue, bool vertical)
    {
        if (vertical)
        {
            var x = WorldToScreen(new Point(worldValue, 0)).X;
            var tb = new TextBlock { Text = worldValue.ToString("0.##", CultureInfo.InvariantCulture), FontSize = 10, Foreground = Brushes.Gray, Background = Brushes.White };
            Canvas.SetLeft(tb, x + 2);
            Canvas.SetTop(tb, 2);
            PlotCanvas.Children.Add(tb);
        }
        else
        {
            var y = WorldToScreen(new Point(0, worldValue)).Y;
            var tb = new TextBlock { Text = worldValue.ToString("0.##", CultureInfo.InvariantCulture), FontSize = 10, Foreground = Brushes.Gray, Background = Brushes.White };
            Canvas.SetLeft(tb, 2);
            Canvas.SetTop(tb, y + 2);
            PlotCanvas.Children.Add(tb);
        }
    }

    private void UpdateOverlay()
    {
        InfoTextBlock.Text = $"点数：{_allPoints.Count}  组数：{_seriesList.Count}  缩放：{_scale:F2}x  连线点：{_linePoints.Count}";
        if (_allPoints.Count > 0)
        {
            var b = GetWorldBounds();
            RangeTextBlock.Text = $"范围：X[{b.MinX:F2}, {b.MaxX:F2}]  Y[{b.MinY:F2}, {b.MaxY:F2}]";
        }
        else
        {
            RangeTextBlock.Text = "范围：--";
        }
        SelectedTextBlock.Text = _selectedPoint is null ? "选中点：无" : $"选中点：{_selectedPoint.Index}   X={_selectedPoint.X:F3}   Y={_selectedPoint.Y:F3}";
    }

    private void UpdateLinePanel()
    {
        LinePointListBox.ItemsSource = null;
        LinePointListBox.ItemsSource = _linePoints.Select((p, i) => new LinePointViewItem(i, p)).ToList();
    }

    private void AddLinePoint(PointItem point, PointItem? anchor)
    {
        if (_linePoints.Any(p => p.Index == point.Index))
        {
            MessageBox.Show($"点位 {point.Index} 已经加入线段集合，不能重复添加。", "重复点提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (anchor is null)
        {
            _linePoints.Add(point);
        }
        else
        {
            var index = _linePoints.FindIndex(p => p.Index == anchor.Index);
            if (index < 0 || index >= _linePoints.Count - 1) _linePoints.Add(point);
            else _linePoints.Insert(index + 1, point);
        }

        UpdateLinePanel();
        Redraw();
    }

    private void MoveSelectedLinePoint(int offset)
    {
        if (LinePointListBox.SelectedItem is not LinePointViewItem item) return;
        var index = item.Index;
        var target = index + offset;
        if (target < 0 || target >= _linePoints.Count) return;
        (_linePoints[index], _linePoints[target]) = (_linePoints[target], _linePoints[index]);
        UpdateLinePanel();
        LinePointListBox.SelectedIndex = target;
        Redraw();
    }

    private void RemoveSelectedLinePoint()
    {
        if (LinePointListBox.SelectedItem is not LinePointViewItem item) return;
        _linePoints.RemoveAt(item.Index);
        UpdateLinePanel();
        Redraw();
    }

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

    private static double Clamp(double value, double min, double max) => Math.Max(min, Math.Min(max, value));
    private Point WorldToScreen(Point world) => new(world.X * _scale + _panOffset.X, -world.Y * _scale + _panOffset.Y);
    private Point ScreenToWorld(Point screen) => new((screen.X - _panOffset.X) / _scale, -(screen.Y - _panOffset.Y) / _scale);
    private bool IsPointVisible(Point screen) => screen.X >= -100 && screen.X <= PlotCanvas.ActualWidth + 100 && screen.Y >= -100 && screen.Y <= PlotCanvas.ActualHeight + 100;

    private static double ChooseNiceStep(double range)
    {
        if (range <= 0) return 1;
        var raw = range / 8.0;
        var exp = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var f = raw / exp;
        var nice = f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10;
        return nice * exp;
    }

    private sealed record PointItem(int Index, double X, double Y);
    private sealed record PointSeries(string Name, IReadOnlyList<PointItem> Points, Brush Brush);
    private sealed record VisualPoint(PointItem Item, Point ScreenPoint, double HitRadius);
    private sealed record WorldBounds(double MinX, double MaxX, double MinY, double MaxY)
    {
        public double Width => Math.Max(0.000001, MaxX - MinX);
        public double Height => Math.Max(0.000001, MaxY - MinY);
    }

    private sealed record LinePointViewItem(int Index, PointItem Point)
    {
        public string DisplayText => $"{Index + 1}. {Point.Index} ({Point.X:F2}, {Point.Y:F2})";
        public override string ToString() => DisplayText;
    }
}