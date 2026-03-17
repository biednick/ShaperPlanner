using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace ShaperCutDepth;

/// <summary>
/// Loads, edits, and saves an SVG file.
/// Manages shaper:cutDepth attributes on shape elements.
/// </summary>
public class SvgDocument
{
    // ── Namespaces ────────────────────────────────────────────────────────────
    public const string ShaperNs  = "http://www.shapertools.com/namespaces/shaper";
    public const string SvgNs     = "http://www.w3.org/2000/svg";
    public const string InkscapeNs = "http://www.inkscape.org/namespaces/inkscape";

    private static readonly XNamespace _shaper = ShaperNs;
    private static readonly XNamespace _svg    = SvgNs;

    private static readonly HashSet<string> _shapeTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "use"
    };

    // ── State ─────────────────────────────────────────────────────────────────
    public string?  FilePath  { get; private set; }
    public XDocument Xml      { get; private set; } = new();
    public List<SvgShape> Shapes { get; private set; } = new();

    // ── Load ──────────────────────────────────────────────────────────────────
    public static SvgDocument Load(string path)
    {
        var doc = new SvgDocument { FilePath = path };

        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore };
        using var reader = XmlReader.Create(path, settings);
        doc.Xml = XDocument.Load(reader, LoadOptions.PreserveWhitespace);

        doc.Shapes = doc.Xml.Descendants()
            .Where(e => _shapeTags.Contains(e.Name.LocalName))
            .Select((e, i) => new SvgShape(e, i))
            .ToList();

        return doc;
    }

    // ── Save ──────────────────────────────────────────────────────────────────
    public void Save(string path)
    {
        EnsureShaperNamespace();
        FilePath = path;

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            Encoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            OmitXmlDeclaration = false,
        };
        using var writer = XmlWriter.Create(path, settings);
        Xml.Save(writer);
    }

    private void EnsureShaperNamespace()
    {
        var root = Xml.Root;
        if (root is null) return;
        if (root.Attribute(XNamespace.Xmlns + "shaper") is null)
            root.Add(new XAttribute(XNamespace.Xmlns + "shaper", ShaperNs));
    }

    // ── Set depth on a shape ─────────────────────────────────────────────────
    /// <summary>depthStr must be a value with unit suffix, e.g. "0.25in" or "5mm".</summary>
    public static void SetCutDepth(SvgShape shape, string depthStr)
    {
        shape.Element.SetAttributeValue(_shaper + "cutDepth", depthStr);
        shape.DepthRaw = depthStr;
        shape.DepthMm  = ParseDepthMm(depthStr);
    }

    internal static double? ParseDepthMm(string? s)
    {
        if (s is null) return null;
        if (s.EndsWith("mm") &&
            double.TryParse(s[..^2], System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var mm))
            return mm;
        if (s.EndsWith("in") &&
            double.TryParse(s[..^2], System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var inches))
            return inches * 25.4;
        return null;
    }

    public static string? GetCutDepth(SvgShape shape)
        => shape.Element.Attribute(_shaper + "cutDepth")?.Value;

    public static void SetCutType(SvgShape shape, string cutType)
    {
        shape.Element.SetAttributeValue(_shaper + "cutType", cutType);
        shape.CutType = cutType;
    }
}

/// <summary>
/// Represents one shape element in the SVG.
/// </summary>
public class SvgShape
{
    public XElement Element  { get; }
    public int      Index    { get; }
    public string   Tag      => Element.Name.LocalName;
    public string   Id       => Element.Attribute("id")?.Value ?? $"#{Index}";
    public double?  DepthMm  { get; set; }
    public string?  DepthRaw { get; set; }
    public string?  CutType  { get; set; }

    // For the annotated list
    public string Depth         => DepthRaw ?? "";
    public string CutTypeLabel  => CutType is not null ? $"  {CutType}" : "";

    public SvgShape(XElement element, int index)
    {
        Element = element;
        Index   = index;

        const string ns = SvgDocument.ShaperNs;

        // Hydrate existing depth from XML (supports both "mm" and "in" suffixes)
        var depthAttr = element.Attribute($"{{{ns}}}cutDepth")?.Value;
        if (depthAttr != null)
        {
            DepthRaw = depthAttr;
            DepthMm  = SvgDocument.ParseDepthMm(depthAttr);
        }

        // Hydrate existing cut type from XML
        CutType = element.Attribute($"{{{ns}}}cutType")?.Value;
    }
}
