using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace ShaperCutDepth;

/// <summary>
/// ViewModel: all application state and commands.
/// The View (MainWindow) binds to this.
/// </summary>
public class MainViewModel : INotifyPropertyChanged
{
    private const double InchToMm = 25.4;

    // ── Document state ────────────────────────────────────────────────────────
    private SvgDocument? _doc;
    public  SvgDocument? Doc => _doc;

    private SvgShape? _selectedShape;
    public SvgShape? SelectedShape
    {
        get => _selectedShape;
        set
        {
            _selectedShape = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectionInfo));
            UpdateDepthBoxFromSelection();
        }
    }

    // ── Annotated shapes list (shown in sidebar) ──────────────────────────────
    public ObservableCollection<SvgShape> AnnotatedShapes { get; } = new();

    private SvgShape? _selectedAnnotation;
    public SvgShape? SelectedAnnotation
    {
        get => _selectedAnnotation;
        set { _selectedAnnotation = value; OnPropertyChanged(); }
    }

    // ── Depth input ───────────────────────────────────────────────────────────
    private string _depthInches = "";
    public string DepthInches
    {
        get => _depthInches;
        set
        {
            _depthInches = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DepthMmLabel));
        }
    }

    public string DepthMmLabel
    {
        get
        {
            if (double.TryParse(DepthInches,
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0)
                return $"= {v * InchToMm:0.####} mm";
            return "";
        }
    }

    // ── Selection info label ─────────────────────────────────────────────────
    public string SelectionInfo
    {
        get
        {
            if (_selectedShape is null) return "Click a path to select it";
            var s = $"Selected: <{_selectedShape.Tag}>\n  id = \"{_selectedShape.Id}\"";
            if (_selectedShape.DepthMm.HasValue)
                s += $"\n  depth = {_selectedShape.DepthMm.Value:0.####}mm";
            return s;
        }
    }

    // ── Zoom ──────────────────────────────────────────────────────────────────
    private double _zoom = 1.0;
    public double Zoom
    {
        get => _zoom;
        set
        {
            _zoom = Math.Clamp(value, 0.05, 20.0);
            OnPropertyChanged();
            OnPropertyChanged(nameof(ZoomLabel));
        }
    }
    public string ZoomLabel => $"{_zoom * 100:0}%";

    // ── Status ────────────────────────────────────────────────────────────────
    private string _statusText = "Open an SVG file to begin  (File → Open SVG…  or  Ctrl+O)";
    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; OnPropertyChanged(); }
    }

    // ── File path display ────────────────────────────────────────────────────
    public string WindowTitle =>
        _doc?.FilePath is string p
            ? $"Shaper Path Planner — {System.IO.Path.GetFileName(p)}"
            : "Shaper Path Planner";

    // ── Commands ──────────────────────────────────────────────────────────────
    public ICommand OpenCommand   { get; }
    public ICommand SaveCommand   { get; }
    public ICommand SaveAsCommand { get; }
    public ICommand ApplyCommand  { get; }
    public ICommand ZoomInCommand  { get; }
    public ICommand ZoomOutCommand { get; }
    public ICommand ZoomFitCommand { get; }

    // Actions that trigger View-side behaviour (file dialogs, zoom-fit, etc.)
    public Action?          RequestOpen    { get; set; }
    public Action?          RequestSave    { get; set; }
    public Action?          RequestSaveAs  { get; set; }
    public Action?          RequestZoomFit { get; set; }
    public Action<string>?  OnError        { get; set; }

    public MainViewModel()
    {
        OpenCommand    = new RelayCommand(_ => RequestOpen?.Invoke());
        SaveCommand    = new RelayCommand(_ => RequestSave?.Invoke(),   _ => _doc != null);
        SaveAsCommand  = new RelayCommand(_ => RequestSaveAs?.Invoke(), _ => _doc != null);
        ApplyCommand   = new RelayCommand(_ => ApplyDepth(),            _ => _selectedShape != null);
        ZoomInCommand  = new RelayCommand(_ => Zoom *= 1.25);
        ZoomOutCommand = new RelayCommand(_ => Zoom *= 0.8);
        ZoomFitCommand = new RelayCommand(_ => RequestZoomFit?.Invoke());
    }

    // ── Open ─────────────────────────────────────────────────────────────────
    public void LoadFile(string path)
    {
        try
        {
            _doc          = SvgDocument.Load(path);
            SelectedShape = null;
            DepthInches   = "";
            RefreshAnnotatedList();
            StatusText = $"Loaded {_doc.Shapes.Count} shapes  ·  {System.IO.Path.GetFileName(path)}";
            OnPropertyChanged(nameof(WindowTitle));
        }
        catch (Exception ex)
        {
            OnError?.Invoke($"Error opening file:\n{ex.Message}");
        }
    }

    // ── Save ─────────────────────────────────────────────────────────────────
    public void SaveToPath(string path)
    {
        try
        {
            _doc!.Save(path);
            StatusText = $"Saved  →  {path}";
            OnPropertyChanged(nameof(WindowTitle));
        }
        catch (Exception ex)
        {
            OnError?.Invoke($"Save error:\n{ex.Message}");
        }
    }

    // ── Apply depth ──────────────────────────────────────────────────────────
    public void ApplyDepth()
    {
        if (_selectedShape is null || _doc is null) return;

        if (!double.TryParse(DepthInches,
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var inches)
            || inches < 0)
        {
            OnError?.Invoke("Enter a positive number in inches (e.g. 0.25)");
            return;
        }

        var mm = Math.Round(inches * InchToMm, 4);
        var depthStr = mm.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + "mm";
        SvgDocument.SetCutDepth(_selectedShape, depthStr);

        StatusText = $"✓  Set {depthStr} on <{_selectedShape.Tag}>  id=\"{_selectedShape.Id}\"";
        RefreshAnnotatedList();
        OnPropertyChanged(nameof(SelectionInfo));
    }

    // ── Quick pick ───────────────────────────────────────────────────────────
    public void QuickPick(double inches)
    {
        DepthInches = inches.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (_selectedShape != null) ApplyDepth();
    }

    // ── Select shape by index ────────────────────────────────────────────────
    public void SelectShapeAtIndex(int index)
    {
        if (_doc is null || index < 0 || index >= _doc.Shapes.Count) return;
        SelectedShape = _doc.Shapes[index];
        StatusText = $"Selected <{SelectedShape.Tag}>  id=\"{SelectedShape.Id}\""
                   + (SelectedShape.DepthMm.HasValue
                          ? $"  •  {SelectedShape.DepthMm.Value:0.####}mm"
                          : "  •  no depth set");
    }

    public void SelectShapeFromAnnotationList(SvgShape shape)
    {
        SelectedShape = shape;
        UpdateDepthBoxFromSelection();
    }

    // ── Helpers ──────────────────────────────────────────────────────────────
    private void UpdateDepthBoxFromSelection()
    {
        if (_selectedShape?.DepthMm.HasValue == true)
            DepthInches = (_selectedShape.DepthMm.Value / InchToMm)
                              .ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
        else
            DepthInches = "";
    }

    public void RefreshAnnotatedList()
    {
        AnnotatedShapes.Clear();
        if (_doc is null) return;
        foreach (var s in _doc.Shapes.Where(s => s.DepthMm.HasValue || s.CutType != null))
            AnnotatedShapes.Add(s);
    }

    // ── INotifyPropertyChanged ────────────────────────────────────────────────
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Simple ICommand implementation.</summary>
public class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute    = execute;
        _canExecute = canExecute;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter)    => _execute(parameter);
    public event EventHandler? CanExecuteChanged
    {
        add    => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
}
