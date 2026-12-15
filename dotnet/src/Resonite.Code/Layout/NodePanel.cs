namespace Resonite.Code.Layout;

/// <summary>A node panel's size as ProtoFluxNodeVisual.BuildUI draws it, in DEFAULT_SCALE units.</summary>
public static class NodePanel
{
    public const double UnitMetres = 0.0009375;
    public const double DefaultWidthUnits = 128;
    public const double HeaderUnits = 24;
    public const double FooterUnits = 16;
    public const double RowUnits = 32;
    public const int ListMinimumRows = 2;
    public const double ReferenceRowUnits = 32;
    // ValueInput.BuildContentUI: a column of value fields, 32 units each and 2 apart
    public const double ContentFieldUnits = 32;
    public const double ContentFieldSpacingUnits = 2;
    // every relay (ValueRelay, ObjectRelay, CallRelay, AsyncCallRelay, ContinuationRelay) overrides its width to 32
    public const double RelayWidthUnits = 32;

    /// <summary>The body is as tall as the longer port side or the node's content, at least one row.</summary>
    public static PanelSize Size(double widthUnits, bool headerAndFooter, int leftRows, int rightRows, int referenceRows, double contentUnits = 0)
    {
        double body = Math.Max(Math.Max(Math.Max(leftRows, rightRows), 1) * RowUnits, contentUnits);
        double units = (headerAndFooter ? HeaderUnits + FooterUnits : 0) + body + referenceRows * ReferenceRowUnits;
        return new PanelSize(widthUnits * UnitMetres, units * UnitMetres);
    }

    /// <summary>A node with a header and footer, the default width and these port rows.</summary>
    public static PanelSize Size(int leftRows, int rightRows) => Size(DefaultWidthUnits, true, leftRows, rightRows, 0);

    /// <summary>A relay: one row each side, no header or footer, 32 wide.</summary>
    public static PanelSize Relay { get; } = Size(RelayWidthUnits, false, 1, 1, 0);

    /// <summary>Height of a column of value fields: one per component or row, four per colour, three per quaternion.</summary>
    public static double ContentUnits(int fields) => fields <= 0 ? 0 : fields * ContentFieldUnits + (fields - 1) * ContentFieldSpacingUnits;

    /// <summary>The rows a list port of this many elements takes.</summary>
    public static int ListRows(int elements) => Math.Max(elements, ListMinimumRows);
}
