using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace ShaperCutDepth;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private SvgShape? _selectedShape;

    // Actual SVG→viewer transform derived from SharpVectors' own rendering via DescendantBounds.
    // More reliable than computing from ActualWidth/viewBoxW because SharpVectors may render
    // at a scale completely unrelated to the control's ActualWidth.
    private (double sx, double sy, double ox, double oy) _actualSvgTransform = (1, 1, 0, 0);
    private bool _actualTransformValid;
    private bool _showHitboxes;

    // Zoom
    private double _zoom = 1.0;

    // SVG dimensions: physical (px) size used for SvgViewer.Width/Height;
    // viewBox used for coordinate math (SVG user units → viewer px).
    private double _viewBoxMinX = 0, _viewBoxMinY = 0;
    private double _viewBoxW = 0, _viewBoxH = 0;

    // Unit toggle
    private bool _useMetric = false;


    // Pan
    private bool   _panning;
    private Point  _panAnchor;
    private double _panH, _panV;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;

        _vm.RequestOpen    = OpenFile;
        _vm.RequestSave    = SaveFile;
        _vm.RequestSaveAs  = SaveFileAs;
        _vm.RequestZoomFit = () => ZoomFitToBounds(null);
        _vm.OnError        = msg => MessageBox.Show(msg, "Error",
                                 MessageBoxButton.OK, MessageBoxImage.Error);

        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(_vm.WindowTitle))
                Title = _vm.WindowTitle;
        };

        DepthBox.TextChanged += (_, _) => UpdateMmLabel();
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // File
    // ═══════════════════════════════════════════════════════════════════════════

    private void OpenFile()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "SVG files (*.svg)|*.svg|All files (*.*)|*.*",
            Title  = "Open SVG"
        };
        if (dlg.ShowDialog() != true) return;
        LoadSvg(dlg.FileName);
    }

    private void LoadSvg(string path)
    {
        _vm.LoadFile(path);
        ClearSelection();
        _geometryCache.Clear();

        if (_vm.Doc is not null)
            BuildGeometryCache();

        try
        {
            var (pw, ph, vbMinX, vbMinY, vbw, vbh) = ReadSvgSize(path);
            _viewBoxMinX = vbMinX;
            _viewBoxMinY = vbMinY;
            _viewBoxW    = vbw;
            _viewBoxH    = vbh;
            // Do NOT set SvgViewer.Width/Height — let SharpVectors size itself naturally.
            // Setting them overrides the control's layout size, so ActualWidth no longer
            // matches the scale SharpVectors uses internally, breaking viewerPt→svgPt math.
            SvgViewer.Source = new Uri(path, UriKind.Absolute);
            _actualTransformValid = false;
            // Defer until SharpVectors has completed layout so DescendantBounds is valid.
            Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    ComputeActualSvgTransform();
                    DrawAllBoundsOverlay();
                    ZoomFitToBounds(GetContentBounds());
                }
                catch { /* SharpVectors not ready yet — user can click Fit to retry */ }
            }, System.Windows.Threading.DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"SVG render error:\n{ex.Message}", "Warning",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// Returns (physicalWidthPx, physicalHeightPx, viewBoxMinX, viewBoxMinY, viewBoxW, viewBoxH).
    /// physicalW/H:     SVG width/height attrs converted to CSS reference pixels (96 dpi).
    ///                  Used to size SvgViewer so SharpVectors renders at the correct scale.
    /// viewBoxMinX/Y:   viewBox origin (first two values). Often non-zero — shifts all content.
    /// viewBoxW/H:      viewBox dimensions in SVG user units.
    private static (double pw, double ph, double vbMinX, double vbMinY, double vbw, double vbh)
        ReadSvgSize(string path)
    {
        try
        {
            var xs = new System.Xml.XmlReaderSettings
                { DtdProcessing = System.Xml.DtdProcessing.Ignore };
            using var xr = System.Xml.XmlReader.Create(path, xs);
            var doc  = System.Xml.Linq.XDocument.Load(xr);
            var root = doc.Root;
            if (root is null) return (800, 600, 0, 0, 800, 600);

            // Parse viewBox — all four values including origin
            double vbMinX = 0, vbMinY = 0, vbw = 0, vbh = 0;
            var vbAttr = root.Attribute("viewBox")?.Value;
            if (vbAttr is not null)
            {
                var p = vbAttr.Replace(',', ' ')
                              .Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (p.Length == 4)
                {
                    double.TryParse(p[0], System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out vbMinX);
                    double.TryParse(p[1], System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out vbMinY);
                    double.TryParse(p[2], System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out vbw);
                    double.TryParse(p[3], System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out vbh);
                }
            }

            // Parse width/height with full CSS unit support → CSS reference pixels (96 dpi)
            static double DimPx(string? v, double fallback)
            {
                if (v is null) return fallback;
                v = v.Trim();
                double factor = 1.0;
                if      (v.EndsWith("mm")) { factor = 96.0 / 25.4;  v = v[..^2]; }
                else if (v.EndsWith("cm")) { factor = 96.0 / 2.54;  v = v[..^2]; }
                else if (v.EndsWith("in")) { factor = 96.0;          v = v[..^2]; }
                else if (v.EndsWith("pt")) { factor = 96.0 / 72.0;  v = v[..^2]; }
                else if (v.EndsWith("pc")) { factor = 96.0 / 6.0;   v = v[..^2]; }
                else                       { v = v.TrimEnd('p','x'); }
                return double.TryParse(v, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var r) ? r * factor : fallback;
            }

            double pw = DimPx(root.Attribute("width")?.Value,  0);
            double ph = DimPx(root.Attribute("height")?.Value, 0);

            // Fill in any missing values
            if (pw <= 0) pw = vbw > 0 ? vbw : 800;
            if (ph <= 0) ph = vbh > 0 ? vbh : 600;
            if (vbw <= 0) vbw = pw;
            if (vbh <= 0) vbh = ph;

            return (pw, ph, vbMinX, vbMinY, vbw, vbh);
        }
        catch { return (800, 600, 0, 0, 800, 600); }
    }

    private void SaveFile()
    {
        if (_vm.Doc?.FilePath is null) { SaveFileAs(); return; }
        _vm.SaveToPath(_vm.Doc.FilePath);
    }

    private void SaveFileAs()
    {
        var dlg = new SaveFileDialog
        {
            Filter     = "SVG files (*.svg)|*.svg|All files (*.*)|*.*",
            Title      = "Save As",
            DefaultExt = ".svg",
            FileName   = System.IO.Path.GetFileName(_vm.Doc?.FilePath ?? "output.svg")
        };
        if (dlg.ShowDialog() != true) return;
        _vm.SaveToPath(dlg.FileName);
    }

    private void MenuExit_Click(object sender, RoutedEventArgs e) => Close();

    // ═══════════════════════════════════════════════════════════════════════════
    // Zoom
    // ═══════════════════════════════════════════════════════════════════════════

    private void SetZoom(double z)
    {
        _zoom = Math.Clamp(z, 0.05, 20.0);
        ZoomTransform.ScaleX = _zoom;
        ZoomTransform.ScaleY = _zoom;
        ZoomLabel.Text       = $"{_zoom * 100:0}%";
    }

    private void ZoomFitToBounds(Rect? contentBoundsInSvg)
    {
        SvgScroller.UpdateLayout();
        double aW = SvgViewer.ActualWidth;
        double aH = SvgViewer.ActualHeight;
        if (aW <= 0 || aH <= 0) return;
        double vw = SvgScroller.ActualWidth  - 20;
        double vh = SvgScroller.ActualHeight - 20;
        if (vw <= 0 || vh <= 0) return;

        // SVG user coords → SvgViewer layout px
        var (sx, sy, ox, oy) = GetSvgToViewerTransform();

        // Content rect in SvgViewer layout px
        double vbW = _viewBoxW > 0 ? _viewBoxW : aW;
        double vbH = _viewBoxH > 0 ? _viewBoxH : aH;
        Rect vb;
        if (contentBoundsInSvg.HasValue && contentBoundsInSvg.Value.Width > 0)
        {
            var b = contentBoundsInSvg.Value;
            vb = new Rect(b.Left * sx + ox, b.Top * sy + oy, b.Width * sx, b.Height * sy);
        }
        else
        {
            vb = new Rect(ox, oy, vbW * sx, vbH * sy);
        }

        // Zoom so content fills viewport with 10% padding
        const double pad = 0.10;
        double z = Math.Min(vw / (vb.Width  * (1 + pad)),
                            vh / (vb.Height * (1 + pad)));
        SetZoom(z);

        // Scroll to center content — defer one tick for ScrollViewer to measure extent
        double scrollX = vb.Left  * z - (vw - vb.Width  * z) / 2.0;
        double scrollY = vb.Top   * z - (vh - vb.Height * z) / 2.0;
        Dispatcher.InvokeAsync(() =>
        {
            SvgScroller.ScrollToHorizontalOffset(Math.Max(0, scrollX));
            SvgScroller.ScrollToVerticalOffset  (Math.Max(0, scrollY));
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void ZoomIn_Click (object s, RoutedEventArgs e) => SetZoom(_zoom * 1.25);
    private void ZoomOut_Click(object s, RoutedEventArgs e) => SetZoom(_zoom * 0.8);
    private void ZoomFit_Click(object s, RoutedEventArgs e)
    {
        if (!_actualTransformValid) ComputeActualSvgTransform();
        ZoomFitToBounds(GetContentBounds());
    }

    private void HitboxToggle_Click(object sender, RoutedEventArgs e)
    {
        _showHitboxes            = !_showHitboxes;
        HitboxToggle.Content     = _showHitboxes ? "☑ Hitboxes" : "⬜ Hitboxes";
        HitboxToggle.Opacity     = _showHitboxes ? 1.0 : 0.45;
        try
        {
            OverlayCanvas.Children.Clear();
            AppendDebugBoundsToOverlay();
            if (_selectedShape is not null) DrawSelectionOverlay();
        }
        catch { /* visual-tree not ready; overlay redrawn on next interaction */ }
    }

    private void SvgScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        double factor  = e.Delta > 0 ? 1.1 : 0.9;
        var    cursor  = e.GetPosition(SvgScroller);
        double oldZoom = _zoom;
        SetZoom(_zoom * factor);
        double ratio = _zoom / oldZoom;
        SvgScroller.ScrollToHorizontalOffset(
            (SvgScroller.HorizontalOffset + cursor.X) * ratio - cursor.X);
        SvgScroller.ScrollToVerticalOffset(
            (SvgScroller.VerticalOffset   + cursor.Y) * ratio - cursor.Y);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Pan
    // ═══════════════════════════════════════════════════════════════════════════

    private void BeginPan(MouseEventArgs e, UIElement capture)
    {
        _panning   = true;
        _panAnchor = e.GetPosition(SvgScroller);
        _panH      = SvgScroller.HorizontalOffset;
        _panV      = SvgScroller.VerticalOffset;
        capture.CaptureMouse();
    }

    private void EndPan(UIElement capture)
    {
        _panning = false;
        capture.ReleaseMouseCapture();
    }

    private void DoPan(MouseEventArgs e)
    {
        if (!_panning) return;
        var pos = e.GetPosition(SvgScroller);
        SvgScroller.ScrollToHorizontalOffset(_panH - (pos.X - _panAnchor.X));
        SvgScroller.ScrollToVerticalOffset  (_panV - (pos.Y - _panAnchor.Y));
    }

    private void Scroller_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.MiddleButton == MouseButtonState.Pressed ||
            e.RightButton  == MouseButtonState.Pressed)
        {
            BeginPan(e, SvgScroller);
            e.Handled = true;
        }
    }

    private void Scroller_MouseMove  (object sender, MouseEventArgs e)        => DoPan(e);
    private void Scroller_MouseUp    (object sender, MouseButtonEventArgs e)
    {
        if (_panning) { EndPan(SvgScroller); e.Handled = true; }
    }

    private void Scroller_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) { }
    private void Scroller_MouseLeftButtonUp  (object sender, MouseButtonEventArgs e) { }

    // ═══════════════════════════════════════════════════════════════════════════
    // Click to select
    // ═══════════════════════════════════════════════════════════════════════════

    private void SvgViewer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm.Doc is null) { BeginPan(e, SvgViewer); return; }

        // Convert mouse position to SVG user-unit coordinates.
        // The SvgViewbox internally scales/repositions its content.
        // We find the actual transform SharpVectors applied and invert it.
        var rawPt    = e.GetPosition(SvgViewer);
        var scrollPt = ScrollerToSvg(e);
        var svgPt    = ViewerToSvg(rawPt);
        int hit      = HitTestShape(svgPt);
        if (hit < 0) hit = HitTestShape(scrollPt);

        // Debug
        int nonNull = _geometryCache.Count(g => g != null);
        var (dsx, dsy, dox, doy) = GetSvgToViewerTransform();
        string dbg = string.Join(" || ", _shapeDebug);
        _vm.StatusText = $"hit={hit} svg=({svgPt.X:0.0},{svgPt.Y:0.0}) " +
                         $"viewer=({rawPt.X:0.0},{rawPt.Y:0.0}) z={_zoom:0.00} " +
                         $"s={dsx:0.0000} ox={dox:0.0} oy={doy:0.0} " +
                         $"aWH=({SvgViewer.ActualWidth:0}x{SvgViewer.ActualHeight:0}) " +
                         $"vb=({_viewBoxMinX:0},{_viewBoxMinY:0},{_viewBoxW:0}x{_viewBoxH:0}) || " +
                         dbg;

        if (hit >= 0)
        {
            e.Handled = true;
            SelectShape(_vm.Doc.Shapes[hit]);
        }
        else
        {
            ClearSelection();
            BeginPan(e, SvgViewer);
        }
    }

    private void SvgViewer_MouseMove(object sender, MouseEventArgs e) => DoPan(e);
    private void SvgViewer_MouseUp  (object sender, MouseButtonEventArgs e)
    {
        if (_panning) { EndPan(SvgViewer); e.Handled = true; }
    }

    /// Derives the SVG→viewer transform by comparing:
    ///   • VisualTreeHelper.GetDescendantBounds(SvgViewer) — where SharpVectors actually painted
    ///   • the union of our geometry-cache bounds              — where we think the SVG content is
    /// This is immune to whatever internal scale SharpVectors chooses, because we measure it
    /// directly from the rendered pixels rather than computing it from ActualWidth/viewBoxW.
    private void ComputeActualSvgTransform()
    {
        _actualTransformValid = false;

        // Visual extent of all content SharpVectors rendered, in SvgViewer layout coords.
        // GetDescendantBounds can throw if SharpVectors hasn't finished its layout pass yet.
        Rect descBounds;
        try { descBounds = VisualTreeHelper.GetDescendantBounds(SvgViewer); }
        catch { return; }

        // SVG-coordinate extent from our geometry cache.
        Rect? svgBounds = null;
        foreach (var geo in _geometryCache)
        {
            if (geo is null) continue;
            var b = geo.Bounds;
            if (!b.IsEmpty && b.Width > 0 && b.Height > 0)
                svgBounds = svgBounds is null ? b : Rect.Union(svgBounds.Value, b);
        }

        // Debug — always visible in status bar so we can diagnose without a breakpoint.
        _vm.StatusText =
            $"descBounds=[{descBounds.X:0.0},{descBounds.Y:0.0} {descBounds.Width:0.0}x{descBounds.Height:0.0}]  " +
            $"svgBounds=[{svgBounds?.X:0.0},{svgBounds?.Y:0.0} {svgBounds?.Width:0.0}x{svgBounds?.Height:0.0}]  " +
            $"aWH=({SvgViewer.ActualWidth:0}x{SvgViewer.ActualHeight:0})  vb=({_viewBoxW:0}x{_viewBoxH:0})";

        if (descBounds.IsEmpty || descBounds.Width <= 0 || descBounds.Height <= 0 || svgBounds is null)
            return;

        double sx = descBounds.Width  / svgBounds.Value.Width;
        double sy = descBounds.Height / svgBounds.Value.Height;
        double ox = descBounds.Left   - svgBounds.Value.Left * sx;
        double oy = descBounds.Top    - svgBounds.Value.Top  * sy;

        _actualSvgTransform   = (sx, sy, ox, oy);
        _actualTransformValid = true;
    }

    /// Returns (scaleX, scaleY, originX, originY) mapping SVG user coords → SvgViewer layout px.
    private (double sx, double sy, double ox, double oy) GetSvgToViewerTransform()
    {
        if (_actualTransformValid)
            return _actualSvgTransform;

        // Fallback (used before ComputeActualSvgTransform has run): compute from viewBox/dimensions.
        double vbW = _viewBoxW > 0 ? _viewBoxW : SvgViewer.ActualWidth;
        double vbH = _viewBoxH > 0 ? _viewBoxH : SvgViewer.ActualHeight;
        double aW  = SvgViewer.ActualWidth;
        double aH  = SvgViewer.ActualHeight;
        if (vbW <= 0 || vbH <= 0 || aW <= 0 || aH <= 0) return (1, 1, 0, 0);
        double s  = Math.Min(aW / vbW, aH / vbH);
        double ox = (aW - vbW * s) / 2.0 - _viewBoxMinX * s;
        double oy = (aH - vbH * s) / 2.0 - _viewBoxMinY * s;
        return (s, s, ox, oy);
    }

    private Point ViewerToSvg(Point viewerPt)
    {
        var (sx, sy, ox, oy) = GetSvgToViewerTransform();
        return new Point((viewerPt.X - ox) / sx, (viewerPt.Y - oy) / sy);
    }

    // Fallback: compute SVG coords from scroller viewport position
    private Point ScrollerToSvg(MouseEventArgs e)
    {
        var vp = e.GetPosition(SvgScroller);
        var viewerPt = new Point(
            (vp.X + SvgScroller.HorizontalOffset) / _zoom,
            (vp.Y + SvgScroller.VerticalOffset)   / _zoom);
        return ViewerToSvg(viewerPt);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Hit-test using WPF geometry parsed from SVG XML
    // ═══════════════════════════════════════════════════════════════════════════

    private int HitTestShape(Point pt)
    {
        if (_vm.Doc is null || _vm.Doc.Shapes.Count == 0) return -1;

        if (_geometryCache.Count != _vm.Doc.Shapes.Count)
            BuildGeometryCache();

        double tol    = 8.0 / _zoom;
        var    hitPen = new Pen(Brushes.Black, Math.Max(tol * 2, 2.0));

        // Pass 1 — stroke hits only (back-to-front so topmost wins).
        // Stroke is checked first, before fill, so clicking on a stroked shape that sits
        // inside a filled shape still selects the stroked shape.
        for (int i = _vm.Doc.Shapes.Count - 1; i >= 0; i--)
        {
            var geo = _geometryCache[i];
            if (geo is null) continue;
            try { if (geo.StrokeContains(hitPen, pt)) return i; }
            catch { }
        }

        // Pass 2 — fill hits, but ONLY for shapes that have a visible SVG fill.
        // Shapes with fill:none are skipped so nested stroke-only shapes remain selectable
        // by clicking in their interior (where an outer fill would otherwise grab the click).
        for (int i = _vm.Doc.Shapes.Count - 1; i >= 0; i--)
        {
            if (i >= _shapeHasFill.Count || !_shapeHasFill[i]) continue;
            var geo = _geometryCache[i];
            if (geo is null) continue;
            try
            {
                if (geo.FillContains(pt, tol, ToleranceType.Absolute)) return i;
                var pg = geo.GetFlattenedPathGeometry(0.01, ToleranceType.Absolute);
                pg.FillRule = FillRule.EvenOdd;
                if (pg.FillContains(pt, tol, ToleranceType.Absolute)) return i;
            }
            catch { }
        }

        // Fallback: smallest bounding box containing the point
        int    bestIdx  = -1;
        double bestArea = double.MaxValue;
        for (int i = 0; i < _vm.Doc.Shapes.Count; i++)
        {
            var geo = _geometryCache[i];
            if (geo is null) continue;
            var b = geo.Bounds;
            if (b.IsEmpty) continue;
            var exp = new Rect(b.X - tol, b.Y - tol, b.Width + tol*2, b.Height + tol*2);
            if (exp.Contains(pt))
            {
                double area = b.Width * b.Height;
                if (area < bestArea) { bestArea = area; bestIdx = i; }
            }
        }
        return bestIdx;
    }

    private readonly List<Geometry?> _geometryCache  = new();
    private readonly List<bool>      _shapeHasFill   = new();  // true ↔ shape has a visible SVG fill
    private readonly List<string>    _shapeDebug     = new();  // raw-bounds + transform info per shape

    private void BuildGeometryCache()
    {
        _geometryCache.Clear();
        _shapeHasFill.Clear();
        _shapeDebug.Clear();
        if (_vm.Doc is null) return;

        // Parse inline CSS classes once so HasVisibleFill can resolve class-based fill rules.
        var cssClasses = ParseSvgStyleBlock(_vm.Doc.Xml);

        var parentMap = new Dictionary<System.Xml.Linq.XElement,
                                       System.Xml.Linq.XElement>();
        foreach (var el in _vm.Doc.Xml.Descendants())
            foreach (var child in el.Elements())
                parentMap[child] = el;

        foreach (var shape in _vm.Doc.Shapes)
        {
            try
            {
                var geo = BuildGeometry(shape.Element);
                if (geo is null)
                {
                    _geometryCache.Add(null);
                    _shapeHasFill.Add(false);
                    _shapeDebug.Add($"<{shape.Tag}> id={shape.Id}: geo=null");
                    continue;
                }

                Rect rawBounds = geo.Bounds;
                var transform  = GetElementTransform(shape.Element, parentMap);

                // Collect ancestor transform strings for debug
                var xforms = new List<string>();
                if (shape.Element.Attribute("transform")?.Value is { } ownT)
                    xforms.Add("own=" + ownT);
                var node = shape.Element;
                while (parentMap.TryGetValue(node, out var par))
                {
                    if (par.Attribute("transform")?.Value is { } pt)
                        xforms.Add($"{par.Name.LocalName}#{par.Attribute("id")?.Value}=" + pt);
                    node = par;
                }

                if (transform is not null) geo.Transform = transform;
                Rect txBounds = geo.Bounds;

                _geometryCache.Add(geo);
                _shapeHasFill.Add(HasVisibleFill(shape.Element, parentMap, cssClasses));
                _shapeDebug.Add(
                    $"<{shape.Tag}> id={shape.Id}  " +
                    $"raw=[{rawBounds.X:0.0},{rawBounds.Y:0.0} {rawBounds.Width:0.0}x{rawBounds.Height:0.0}]  " +
                    $"tx=[{txBounds.X:0.0},{txBounds.Y:0.0} {txBounds.Width:0.0}x{txBounds.Height:0.0}]  " +
                    $"xforms=[{string.Join("; ", xforms)}]");
            }
            catch (Exception ex)
            {
                _geometryCache.Add(null);
                _shapeHasFill.Add(false);
                _shapeDebug.Add($"<{shape.Tag}> id={shape.Id}: EXCEPTION {ex.Message}");
            }
        }
    }

    /// Parses the first SVG <style> block and returns a map of
    /// CSS class name → {property → value} for use in fill detection.
    private static Dictionary<string, Dictionary<string, string>>
        ParseSvgStyleBlock(System.Xml.Linq.XDocument doc)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(
            StringComparer.OrdinalIgnoreCase);
        var styleEl = doc.Descendants()
                         .FirstOrDefault(e => e.Name.LocalName
                                               .Equals("style", StringComparison.OrdinalIgnoreCase));
        if (styleEl is null) return result;

        var re = new System.Text.RegularExpressions.Regex(
            @"\.([\w-]+)\s*\{([^}]*)\}",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        foreach (System.Text.RegularExpressions.Match m in re.Matches(styleEl.Value))
        {
            var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var decl in m.Groups[2].Value.Split(';',
                         StringSplitOptions.RemoveEmptyEntries))
            {
                var idx = decl.IndexOf(':');
                if (idx > 0)
                    props[decl[..idx].Trim()] = decl[(idx + 1)..].Trim();
            }
            result[m.Groups[1].Value] = props;
        }
        return result;
    }

    /// Returns true if the element has a visible SVG fill (not "none" / "transparent").
    /// Resolves: inline style → fill attribute → CSS classes → inherited parent fill.
    /// Defaults to true (SVG default fill is black) when nothing explicitly says otherwise.
    private static bool HasVisibleFill(
        System.Xml.Linq.XElement el,
        Dictionary<System.Xml.Linq.XElement, System.Xml.Linq.XElement> parentMap,
        Dictionary<string, Dictionary<string, string>> cssClasses)
    {
        // Walk from element up through parents; first explicit fill wins.
        System.Xml.Linq.XElement? node = el;
        while (node is not null)
        {
            // 1. Inline style attribute
            var styleAttr = node.Attribute("style")?.Value;
            if (styleAttr is not null)
            {
                var fill = GetInlineStyleProperty(styleAttr, "fill");
                if (fill is not null) return !IsNoneFill(fill);
            }

            // 2. Direct fill attribute
            var fillAttr = node.Attribute("fill")?.Value;
            if (fillAttr is not null) return !IsNoneFill(fillAttr);

            // 3. CSS class(es)
            var classAttr = node.Attribute("class")?.Value;
            if (classAttr is not null)
            {
                foreach (var cls in classAttr.Split(' ',
                             StringSplitOptions.RemoveEmptyEntries))
                {
                    if (cssClasses.TryGetValue(cls, out var props) &&
                        props.TryGetValue("fill", out var fill))
                        return !IsNoneFill(fill);
                }
            }

            parentMap.TryGetValue(node, out node);
        }
        return true; // SVG default fill is black
    }

    private static bool IsNoneFill(string v) =>
        v.Equals("none", StringComparison.OrdinalIgnoreCase) ||
        v.Equals("transparent", StringComparison.OrdinalIgnoreCase);

    private static string? GetInlineStyleProperty(string style, string property)
    {
        foreach (var decl in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = decl.IndexOf(':');
            if (idx <= 0) continue;
            if (decl[..idx].Trim().Equals(property, StringComparison.OrdinalIgnoreCase))
                return decl[(idx + 1)..].Trim();
        }
        return null;
    }

    private static Geometry? BuildGeometry(System.Xml.Linq.XElement el)
    {
        string tag = el.Name.LocalName.ToLowerInvariant();
        try
        {
            switch (tag)
            {
                case "path":
                {
                    var d = el.Attribute("d")?.Value;
                    if (string.IsNullOrWhiteSpace(d)) return null;
                    return Geometry.Parse(d);
                }
                case "rect":
                {
                    double x=GD(el,"x"), y=GD(el,"y"), w=GD(el,"width"), h=GD(el,"height");
                    double rx=GD(el,"rx"), ry=GD(el,"ry");
                    return new RectangleGeometry(new Rect(x,y,w,h), rx, ry);
                }
                case "circle":
                {
                    double cx=GD(el,"cx"), cy=GD(el,"cy"), r=GD(el,"r");
                    return new EllipseGeometry(new Point(cx,cy), r, r);
                }
                case "ellipse":
                {
                    double cx=GD(el,"cx"), cy=GD(el,"cy"), rx=GD(el,"rx"), ry=GD(el,"ry");
                    return new EllipseGeometry(new Point(cx,cy), rx, ry);
                }
                case "line":
                {
                    var sg = new StreamGeometry();
                    using var ctx = sg.Open();
                    ctx.BeginFigure(new Point(GD(el,"x1"),GD(el,"y1")), false, false);
                    ctx.LineTo(new Point(GD(el,"x2"),GD(el,"y2")), true, false);
                    return sg;
                }
                case "polyline":
                case "polygon":
                {
                    var pts = ParsePoints(el.Attribute("points")?.Value);
                    if (pts.Count == 0) return null;
                    var sg = new StreamGeometry();
                    using var ctx = sg.Open();
                    bool closed = tag == "polygon";
                    ctx.BeginFigure(pts[0], closed, closed);
                    ctx.PolyLineTo(pts.Skip(1).ToList(), true, false);
                    return sg;
                }
                default: return null;
            }
        }
        catch { return null; }
    }

    private static double GD(System.Xml.Linq.XElement el, string attr)
    {
        var v = el.Attribute(attr)?.Value;
        if (v is null) return 0;
        return double.TryParse(v.Trim(), System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : 0;
    }

    private static List<Point> ParsePoints(string? pts)
    {
        var result = new List<Point>();
        if (string.IsNullOrWhiteSpace(pts)) return result;
        var tokens = System.Text.RegularExpressions.Regex
                           .Split(pts.Trim(), @"[\s,]+");
        var nums = tokens
            .Where(s => !string.IsNullOrEmpty(s))
            .Select(s => double.TryParse(s, System.Globalization.NumberStyles.Any,
                             System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0.0)
            .ToList();
        for (int i = 0; i + 1 < nums.Count; i += 2)
            result.Add(new Point(nums[i], nums[i+1]));
        return result;
    }

    private static Transform? GetElementTransform(
        System.Xml.Linq.XElement el,
        Dictionary<System.Xml.Linq.XElement, System.Xml.Linq.XElement> parentMap)
    {
        var group = new TransformGroup();

        // Apply the element's OWN transform first (innermost)
        var ownT = el.Attribute("transform")?.Value;
        if (!string.IsNullOrWhiteSpace(ownT))
        {
            var parsed = ParseSvgTransform(ownT);
            if (parsed is not null) group.Children.Add(parsed);
        }

        // Then each ancestor's transform, inner-to-outer
        var node = el;
        while (parentMap.TryGetValue(node, out var parent))
        {
            var t = parent.Attribute("transform")?.Value;
            if (!string.IsNullOrWhiteSpace(t))
            {
                var parsed = ParseSvgTransform(t);
                if (parsed is not null) group.Children.Add(parsed);
            }
            node = parent;
        }
        return group.Children.Count > 0 ? group : null;
    }

    private static Transform? ParseSvgTransform(string t)
    {
        t = t.Trim();
        // Match ALL transform functions in the attribute (e.g. "translate(x,y) scale(s)")
        var re = new System.Text.RegularExpressions.Regex(
            @"(matrix|translate|scale|rotate|skewX|skewY)\s*\(([^)]*)\)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var results = new List<Transform>();
        foreach (System.Text.RegularExpressions.Match m in re.Matches(t))
        {
            try
            {
                var func = m.Groups[1].Value.ToLowerInvariant();
                var args = m.Groups[2].Value
                    .Split(new[]{' ', ',', '\t'}, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => double.TryParse(s, System.Globalization.NumberStyles.Any,
                                     System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0.0)
                    .ToArray();
                Transform? tr = func switch
                {
                    "matrix"    when args.Length >= 6 =>
                        new MatrixTransform(args[0],args[1],args[2],args[3],args[4],args[5]),
                    "translate" when args.Length >= 1 =>
                        new TranslateTransform(args[0], args.Length > 1 ? args[1] : 0),
                    "scale"     when args.Length >= 1 =>
                        new ScaleTransform(args[0], args.Length > 1 ? args[1] : args[0]),
                    "rotate"    when args.Length >= 1 =>
                        new RotateTransform(args[0],
                            args.Length >= 3 ? args[1] : 0,
                            args.Length >= 3 ? args[2] : 0),
                    _ => null
                };
                if (tr != null) results.Add(tr);
            }
            catch { }
        }
        if (results.Count == 0) return null;
        if (results.Count == 1) return results[0];
        var group = new TransformGroup();
        foreach (var r in results) group.Children.Add(r);
        return group;
    }

    private Rect? GetContentBounds()
    {
        // Try WPF geometry bounds first
        if (_geometryCache.Count > 0)
        {
            Rect? total = null;
            foreach (var geo in _geometryCache)
            {
                if (geo is null) continue;
                try
                {
                    var b = geo.Bounds;
                    if (!b.IsEmpty && b.Width > 0 && b.Height > 0)
                        total = total is null ? b : Rect.Union(total.Value, b);
                }
                catch { }
            }
            if (total.HasValue) return total;
        }

        // Fallback: extract ALL numbers from path data, clamp to viewBox.
        if (_vm.Doc is null) return null;
        double svgW = _viewBoxW > 0 ? _viewBoxW : SvgViewer.Width;
        double svgH = _viewBoxH > 0 ? _viewBoxH : SvgViewer.Height;
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        bool any = false;

        var numRe = new System.Text.RegularExpressions.Regex(@"-?\d+\.?\d*");

        foreach (var shape in _vm.Doc.Shapes)
        {
            try
            {
                string tag = shape.Tag.ToLowerInvariant();
                var vals = new List<double>();

                if (tag == "path")
                {
                    foreach (System.Text.RegularExpressions.Match m in
                             numRe.Matches(shape.Element.Attribute("d")?.Value ?? ""))
                        if (double.TryParse(m.Value, System.Globalization.NumberStyles.Any,
                                System.Globalization.CultureInfo.InvariantCulture, out var v))
                            vals.Add(v);
                }
                else if (tag == "rect")
                {
                    double x=GD(shape.Element,"x"), y=GD(shape.Element,"y");
                    double w=GD(shape.Element,"width"), h=GD(shape.Element,"height");
                    vals.AddRange(new[]{ x, x+w, y, y+h });
                }
                else if (tag == "circle")
                {
                    double cx=GD(shape.Element,"cx"), cy=GD(shape.Element,"cy"), r=GD(shape.Element,"r");
                    vals.AddRange(new[]{ cx-r, cx+r, cy-r, cy+r });
                }
                else if (tag == "ellipse")
                {
                    double cx=GD(shape.Element,"cx"), cy=GD(shape.Element,"cy");
                    double rx=GD(shape.Element,"rx"), ry=GD(shape.Element,"ry");
                    vals.AddRange(new[]{ cx-rx, cx+rx, cy-ry, cy+ry });
                }

                double limit = Math.Max(svgW, svgH);
                foreach (var v in vals.Where(v => v >= 0 && v <= limit))
                {
                    if (v < minX) minX = v; if (v > maxX) maxX = v;
                    if (v < minY) minY = v; if (v > maxY) maxY = v;
                    any = true;
                }
            }
            catch { }
        }

        if (!any || maxX <= minX || maxY <= minY) return null;
        return new Rect(Math.Max(0,minX), Math.Max(0,minY),
                        Math.Min(svgW,maxX) - Math.Max(0,minX),
                        Math.Min(svgH,maxY) - Math.Max(0,minY));
    }

    private void SelectShape(SvgShape shape)
    {
        _selectedShape    = shape;
        _vm.SelectedShape = shape;

        SelectionLabel.Text = BuildSelectionLabel(shape);
        _vm.StatusText = $"Selected <{shape.Tag}>  id=\"{shape.Id}\""
                       + (shape.DepthMm.HasValue
                              ? $"  •  {shape.DepthMm.Value:0.####}mm"
                              : "  •  no depth set");

        DepthBox.Text = shape.DepthMm.HasValue
            ? (_useMetric
                  ? shape.DepthMm.Value.ToString("0.####",
                        System.Globalization.CultureInfo.InvariantCulture)
                  : (shape.DepthMm.Value / 25.4).ToString("0.#####",
                        System.Globalization.CultureInfo.InvariantCulture))
            : "";

        UpdateCutTypeButtons();
        DrawSelectionOverlay();
    }

    private void ClearSelection()
    {
        _selectedShape    = null;
        _vm.SelectedShape = null;
        SelectionLabel.Text = "Click a path to select it";
        DepthBox.Text       = "";
        OverlayCanvas.Children.Clear();
        AppendDebugBoundsToOverlay();
        UpdateCutTypeButtons();
    }

    private string BuildSelectionLabel(SvgShape shape)
    {
        var s = $"Selected: <{shape.Tag}>\n  id = \"{shape.Id}\"";
        if (shape.DepthMm.HasValue)
            s += _useMetric
                ? $"\n  depth = {shape.DepthMm.Value:0.####}mm"
                : $"\n  depth = {shape.DepthMm.Value / 25.4:0.#####}\"";
        if (shape.CutType is not null)
            s += $"\n  type  = {shape.CutType}";
        return s;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Selection overlay
    // ═══════════════════════════════════════════════════════════════════════════

    /// Draws a cyan bounding box for every shape in the geometry cache.
    /// Lets you visually confirm that hit-test geometry aligns with the visual render.
    /// Appends a cyan bounding box for every shape in the geometry cache to OverlayCanvas.
    /// Call after clearing the canvas so the debug boxes appear beneath the selection rect.
    private void AppendDebugBoundsToOverlay()
    {
        if (!_showHitboxes) return;
        var (sx, sy, ox, oy) = GetSvgToViewerTransform();
        foreach (var geo in _geometryCache)
        {
            if (geo is null) continue;
            try
            {
                var b = geo.Bounds;
                if (b.IsEmpty) continue;
                var rect = new Rectangle
                {
                    Width            = b.Width  * sx,
                    Height           = b.Height * sy,
                    Stroke           = Brushes.Cyan,
                    StrokeThickness  = 1.0,
                    Fill             = new SolidColorBrush(Color.FromArgb(25, 0, 255, 255)),
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(rect, b.X * sx + ox);
                Canvas.SetTop (rect, b.Y * sy + oy);
                OverlayCanvas.Children.Add(rect);
            }
            catch { }
        }
    }

    private void DrawAllBoundsOverlay()
    {
        OverlayCanvas.Children.Clear();
        AppendDebugBoundsToOverlay();
    }

    private void DrawSelectionOverlay()
    {
        OverlayCanvas.Children.Clear();
        AppendDebugBoundsToOverlay();
        if (_selectedShape is null) return;
        try
        {
            int idx = _vm.Doc!.Shapes.IndexOf(_selectedShape);
            var geo = idx >= 0 && idx < _geometryCache.Count ? _geometryCache[idx] : null;
            if (geo is null) return;

            var b = geo.Bounds;
            if (b.IsEmpty) return;

            // Convert SVG bounds to SvgViewer layout space using exact SharpVectors transform
            var (sx, sy, ox, oy) = GetSvgToViewerTransform();
            double rx = b.X * sx + ox;
            double ry = b.Y * sy + oy;
            double rw = b.Width  * sx;
            double rh = b.Height * sy;

            var rect = new Rectangle
            {
                Width            = rw + 8,
                Height           = rh + 8,
                Stroke           = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x35)),
                StrokeThickness  = 2.5,
                StrokeDashArray  = new DoubleCollection { 5, 3 },
                Fill             = new SolidColorBrush(Color.FromArgb(35, 0xFF, 0x6B, 0x35)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(rect, rx - 4);
            Canvas.SetTop (rect, ry - 4);
            OverlayCanvas.Children.Add(rect);
        }
        catch { }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Apply depth
    // ═══════════════════════════════════════════════════════════════════════════

    private void Apply_Click(object sender, RoutedEventArgs e) => ApplyDepth();

    private void DepthBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return || e.Key == Key.Enter)
        {
            ApplyDepth();
            e.Handled = true;
        }
    }

    private void ApplyDepth()
    {
        if (_selectedShape is null)
        {
            MessageBox.Show("Click a path on the canvas first.",
                            "No selection", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!double.TryParse(DepthBox.Text.Trim(),
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var inputVal)
            || inputVal < 0)
        {
            var example = _useMetric ? "e.g. 12.5" : "e.g. 0.25";
            MessageBox.Show($"Enter a positive number ({example}).",
                            "Invalid value", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string depthStr = _useMetric
            ? Math.Round(inputVal, 4).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + "mm"
            : Math.Round(inputVal, 5).ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture) + "in";

        SvgDocument.SetCutDepth(_selectedShape, depthStr);
        SelectionLabel.Text = BuildSelectionLabel(_selectedShape);
        _vm.StatusText      = $"✓  Set {depthStr} on <{_selectedShape.Tag}>  id=\"{_selectedShape.Id}\"";
        _vm.RefreshAnnotatedList();
    }

    private void UpdateMmLabel()
    {
        if (double.TryParse(DepthBox.Text.Trim(),
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0)
            MmLabel.Text = _useMetric
                ? $"= {v / 25.4:0.#####} in"
                : $"= {v * 25.4:0.####} mm";
        else
            MmLabel.Text = "";
    }

    private void QuickPick_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn &&
            double.TryParse(btn.Tag?.ToString(),
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var val))
        {
            DepthBox.Text = val.ToString(System.Globalization.CultureInfo.InvariantCulture);
            ApplyDepth();
        }
    }

    private void Unit_Changed(object sender, System.Windows.RoutedEventArgs e)
    {
        if (RadioMm is null || QuickIn is null || QuickMm is null || DepthLabel is null)
            return;

        _useMetric = RadioMm.IsChecked == true;
        DepthLabel.Text = _useMetric ? "Cut depth  (mm):" : "Cut depth  (inches):";
        QuickIn.Visibility = _useMetric ? Visibility.Collapsed : Visibility.Visible;
        QuickMm.Visibility = _useMetric ? Visibility.Visible   : Visibility.Collapsed;

        if (double.TryParse(DepthBox.Text.Trim(),
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0)
        {
            double converted = _useMetric ? v * 25.4 : v / 25.4;
            DepthBox.Text = converted.ToString("0.####",
                System.Globalization.CultureInfo.InvariantCulture);
        }

        if (_selectedShape?.DepthMm.HasValue == true)
            SelectionLabel.Text = BuildSelectionLabel(_selectedShape);

        UpdateMmLabel();
    }

    private void CutType_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedShape is null)
        {
            MessageBox.Show("Click a path on the canvas first.",
                            "No selection", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (sender is Button btn && btn.Tag is string cutType)
        {
            SvgDocument.SetCutType(_selectedShape, cutType);
            SelectionLabel.Text = BuildSelectionLabel(_selectedShape);
            _vm.StatusText      = $"✓  Set cut type \"{cutType}\" on <{_selectedShape.Tag}>  id=\"{_selectedShape.Id}\"";
            _vm.RefreshAnnotatedList();
            UpdateCutTypeButtons();
        }
    }

    private void UpdateCutTypeButtons()
    {
        var active    = _selectedShape?.CutType;
        var activeBrush   = (Brush)FindResource("Accent");
        var inactiveBrush = (Brush)FindResource("BgPanel");
        foreach (var btn in new[] { BtnOutside, BtnInside, BtnOnline, BtnPocket, BtnGuide })
            btn.Background = (btn.Tag as string) == active ? activeBrush : inactiveBrush;
    }

    private void AnnotatedList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AnnotatedList.SelectedItem is SvgShape shape)
            SelectShape(shape);
    }
}
