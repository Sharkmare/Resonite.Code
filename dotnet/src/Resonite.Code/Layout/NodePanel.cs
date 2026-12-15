namespace Resonite.Code.Layout;

/// <summary>A node panel's size as the engine draws it (ProtoFluxNodeVisual.BuildUI), in UI units of
/// ProtoFluxNodeVisual.DEFAULT_SCALE: the node's OverrideWidth or 128 wide; a 24 header and a 16 footer unless the node
/// suppresses both (relays and casts do); a body of 32 per row of the longer port side, a list port counting its elements
/// with at least two, or the node's own content when that is taller; and 32 per reference row below.</summary>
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

    /// <summary>The ports stand in two overlapping columns, so the body is as tall as the longer side (or the node's own
    /// content, which shares that space), at least one row.</summary>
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

    /// <summary>The height of a column of value fields: one per vector component or matrix row, four for a colour, three
    /// for a quaternion, one for anything else.</summary>
    public static double ContentUnits(int fields) => fields <= 0 ? 0 : fields * ContentFieldUnits + (fields - 1) * ContentFieldSpacingUnits;

    /// <summary>The rows a list port of this many elements takes.</summary>
    public static int ListRows(int elements) => Math.Max(elements, ListMinimumRows);
}
