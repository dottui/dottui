// SPDX-License-Identifier: MIT


using DotTui.Widgets;

namespace DotTui;

/// <summary>The axis along which <see cref="Layout.Split"/> divides a <see cref="Rect"/>.</summary>
public enum Axis
{
    /// <summary>Divide the area into columns running left to right.</summary>
    Horizontal,
    /// <summary>Divide the area into rows running top to bottom.</summary>
    Vertical
}

/// <summary>How <see cref="Layout.Split"/> distributes leftover space along the split axis once every constraint has been resolved.</summary>
public enum Alignment
{
    /// <summary>Pack segments against the start of the axis; leftover space trails after the last segment.</summary>
    Start,
    /// <summary>Center the packed segments, splitting leftover space evenly before the first and after the last.</summary>
    Center,
    /// <summary>Pack segments against the end of the axis; leftover space leads before the first segment.</summary>
    End,
    /// <summary>Distribute leftover space evenly between segments, with none before the first or after the last.</summary>
    SpaceBetween,
    /// <summary>Distribute leftover space in equal gaps around each segment, including half-gaps at both ends.</summary>
    SpaceAround,
    /// <summary>Distribute leftover space in equal gaps between and around every segment, including both ends.</summary>
    SpaceEvenly
}

/// <summary>The sizing rule a <see cref="Constraint"/> applies when <see cref="Layout.Split"/> resolves it against the available space.</summary>
public enum ConstraintKind
{
    /// <summary>A fixed number of cells, produced by <see cref="Constraint.Length"/>.</summary>
    Length,
    /// <summary>A percentage of the available space, produced by <see cref="Constraint.Percentage"/>.</summary>
    Percentage,
    /// <summary>A numerator/denominator fraction of the available space, produced by <see cref="Constraint.Ratio"/>.</summary>
    Ratio,
    /// <summary>A desired minimum cell count that shrinks before other segments when space runs short, produced by <see cref="Constraint.Min"/>.</summary>
    Min,
    /// <summary>A cap on how many cells a segment may absorb from leftover space, produced by <see cref="Constraint.Max"/>.</summary>
    Max,
    /// <summary>A weighted share of whatever space remains once every other constraint is satisfied, produced by <see cref="Constraint.Fill"/>.</summary>
    Fill
}

/// <summary>One segment's sizing rule for <see cref="Layout.Split"/>. Construct instances with the <see cref="Length"/>, <see cref="Percentage"/>,
/// <see cref="Ratio"/>, <see cref="Min"/>, <see cref="Max"/> or <see cref="Fill"/> factory rather than the primary constructor directly.</summary>
/// <param name="Kind">Which sizing rule this constraint applies.</param>
/// <param name="Value">The rule's primary value: cell count for <see cref="ConstraintKind.Length"/>/<see cref="ConstraintKind.Min"/>/<see cref="ConstraintKind.Max"/>, percent for <see cref="ConstraintKind.Percentage"/>, numerator for <see cref="ConstraintKind.Ratio"/>, or weight for <see cref="ConstraintKind.Fill"/>.</param>
/// <param name="Secondary">The ratio denominator; unused by every other kind.</param>
public readonly record struct Constraint(ConstraintKind Kind, double Value, double Secondary = 0)
{
    /// <summary>A fixed-size segment of exactly <paramref name="cells"/> cells.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cells"/> is negative.</exception>
    public static Constraint Length(int cells) => cells < 0 ? throw new ArgumentOutOfRangeException(nameof(cells)) : new(ConstraintKind.Length, cells);
    /// <summary>A segment sized as <paramref name="percent"/> percent of the available space.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="percent"/> is not finite or outside 0-100.</exception>
    public static Constraint Percentage(double percent) => !double.IsFinite(percent) || percent is < 0 or > 100 ? throw new ArgumentOutOfRangeException(nameof(percent)) : new(ConstraintKind.Percentage, percent);
    /// <summary>A segment sized as <paramref name="numerator"/>/<paramref name="denominator"/> of the available space.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="numerator"/> is negative, or <paramref name="denominator"/> is not positive.</exception>
    public static Constraint Ratio(int numerator, int denominator) => numerator < 0 || denominator <= 0 ? throw new ArgumentOutOfRangeException(nameof(numerator)) : new(ConstraintKind.Ratio, numerator, denominator);
    /// <summary>A segment that requests at least <paramref name="cells"/> cells, but is the first to shrink when space runs short.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cells"/> is negative.</exception>
    public static Constraint Min(int cells) => cells < 0 ? throw new ArgumentOutOfRangeException(nameof(cells)) : new(ConstraintKind.Min, cells);
    /// <summary>A segment that never grows past <paramref name="cells"/> cells even when leftover space is distributed to it.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cells"/> is negative.</exception>
    public static Constraint Max(int cells) => cells < 0 ? throw new ArgumentOutOfRangeException(nameof(cells)) : new(ConstraintKind.Max, cells);
    /// <summary>A segment that takes a <paramref name="weight"/>-proportioned share of whatever space remains once every other constraint is satisfied.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="weight"/> is not finite or negative.</exception>
    public static Constraint Fill(double weight = 1) => !double.IsFinite(weight) || weight < 0 ? throw new ArgumentOutOfRangeException(nameof(weight)) : new(ConstraintKind.Fill, weight);
}
/// <summary>Extra behaviour for <see cref="Layout.Split"/> and <see cref="LayoutEngine.Split"/> beyond the constraint list: a margin to subtract first, a fixed gap between segments, and how leftover space is aligned.</summary>
public readonly record struct SplitOptions
{
    /// <summary>The fixed gap, in cells, inserted between adjacent segments.</summary>
    public int Gap { get; init; }
    /// <summary>The inset subtracted from the area before splitting it.</summary>
    public Insets Margin { get; init; }
    /// <summary>How leftover space beyond the resolved segments is distributed along the axis.</summary>
    public Alignment Alignment { get; init; }
    /// <summary>Creates split options with the given gap, margin and alignment.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="gap"/> is negative.</exception>
    public SplitOptions(int gap = 0, Insets margin = default, Alignment alignment = Alignment.Start) { if (gap < 0) throw new ArgumentOutOfRangeException(nameof(gap)); Gap = gap; Margin = margin; Alignment = alignment; }
}
/// <summary>Allocation-free, stateless entry point for dividing a <see cref="Rect"/> into segments. Prefer <see cref="LayoutEngine"/> when the same
/// split recomputes every frame and its result is worth caching.</summary>
public static class Layout
{
    /// <summary>Divides <paramref name="area"/> along <paramref name="axis"/> into one <see cref="Rect"/> per constraint, written into <paramref name="destination"/> in order.
    /// After subtracting <paramref name="options"/>'s margin and any fixed gaps, <see cref="ConstraintKind.Length"/>, <see cref="ConstraintKind.Percentage"/> (floored),
    /// <see cref="ConstraintKind.Ratio"/> (floored) and <see cref="ConstraintKind.Min"/> requests are sized first; <see cref="ConstraintKind.Fill"/> and
    /// <see cref="ConstraintKind.Max"/> start at zero. If the requests exceed the available space, every segment shrinks proportionally using largest
    /// remainders in source order. Otherwise the remaining space is handed out by <see cref="ConstraintKind.Fill"/> weight and unit weight for
    /// <see cref="ConstraintKind.Min"/>/<see cref="ConstraintKind.Max"/>, repeatedly respecting each <see cref="ConstraintKind.Max"/> cap. Any final slack
    /// is placed according to <see cref="SplitOptions.Alignment"/>. Returned rectangles never overlap or leave the parent bounds.</summary>
    /// <exception cref="ArgumentException"><paramref name="destination"/>'s length does not equal <paramref name="constraints"/>'s length.</exception>
    public static void Split(Rect area, Axis axis, ReadOnlySpan<Constraint> constraints, Span<Rect> destination, SplitOptions options = default)
    {
        if (destination.Length != constraints.Length) throw new ArgumentException("Destination length must equal constraint count.", nameof(destination));
        var inner = area.Deflate(options.Margin); var total = axis == Axis.Horizontal ? inner.Width : inner.Height; var gaps = Math.Min(total, checked(options.Gap * Math.Max(0, constraints.Length - 1))); var available = Math.Max(0, total - gaps);
        Span<int> sizes = constraints.Length <= 128 ? stackalloc int[constraints.Length] : new int[constraints.Length]; Span<double> weights = constraints.Length <= 128 ? stackalloc double[constraints.Length] : new double[constraints.Length]; var requested = 0;
        for (var i = 0; i < constraints.Length; i++) { var c = constraints[i]; var n = c.Kind switch { ConstraintKind.Length or ConstraintKind.Min => (int)Math.Min(int.MaxValue, c.Value), ConstraintKind.Percentage => (int)Math.Floor(available * c.Value / 100), ConstraintKind.Ratio => (int)Math.Floor(available * c.Value / c.Secondary), _ => 0 }; sizes[i] = Math.Max(0, n); requested = checked(requested + sizes[i]); if (c.Kind == ConstraintKind.Fill) weights[i] = c.Value; else if (c.Kind is ConstraintKind.Min or ConstraintKind.Max) weights[i] = 1; }
        if (requested > available) { var assigned = 0; for (var i = 0; i < sizes.Length; i++) { var exact = (double)sizes[i] * available / requested; sizes[i] = (int)Math.Floor(exact); assigned += sizes[i]; } for (var i = 0; i < sizes.Length && assigned < available; i++) if (sizes[i] < constraints[i].Value) { sizes[i]++; assigned++; } }
        else { var remaining = available - requested; var weightSum = weights.ToArray().Sum(); while (remaining > 0) { if (weightSum <= 0) break; var gave = 0; for (var i = 0; i < sizes.Length && remaining > 0; i++) { if (weights[i] <= 0) continue; if (constraints[i].Kind == ConstraintKind.Max && sizes[i] >= constraints[i].Value) continue; sizes[i]++; remaining--; gave++; } if (gave == 0) break; } }
        var used = sizes.ToArray().Sum() + gaps; var slack = Math.Max(0, total - used); var offset = options.Alignment switch { Alignment.Center => slack / 2, Alignment.End => slack, Alignment.SpaceAround => slack / (constraints.Length * 2), Alignment.SpaceEvenly => slack / (constraints.Length + 1), _ => 0 }; var extraGap = options.Alignment switch { Alignment.SpaceBetween when constraints.Length > 1 => slack / (constraints.Length - 1), Alignment.SpaceAround => slack / Math.Max(1, constraints.Length), Alignment.SpaceEvenly => slack / Math.Max(1, constraints.Length + 1), _ => 0 }; var remainder = options.Alignment switch { Alignment.SpaceBetween when constraints.Length > 1 => slack % (constraints.Length - 1), Alignment.SpaceAround => slack % Math.Max(1, constraints.Length), Alignment.SpaceEvenly => slack % Math.Max(1, constraints.Length + 1), _ => 0 }; var pos = (axis == Axis.Horizontal ? inner.X : inner.Y) + offset;
        for (var i = 0; i < sizes.Length; i++) { var s = sizes[i]; destination[i] = axis == Axis.Horizontal ? new Rect(pos, inner.Y, s, inner.Height) : new Rect(inner.X, pos, inner.Width, s); pos += s; if (i < sizes.Length - 1) { pos += options.Gap + extraGap + (remainder > 0 ? 1 : 0); remainder--; } }
    }
}
/// <summary>A single-owner wrapper around <see cref="Layout.Split"/> with a bounded least-recently-used
/// cache keyed by area, axis, constraints and options.</summary>
public sealed class LayoutEngine
{
    private readonly int _capacity;
    private readonly Dictionary<LayoutKey, CacheEntry> _cache = new(new LayoutKeyComparer());
    private readonly LinkedList<LayoutKey> _lru = [];
    private int _active;

    /// <summary>Creates a layout engine that retains at most <paramref name="cacheCapacity"/> resolved splits.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cacheCapacity"/> is not positive.</exception>
    public LayoutEngine(int cacheCapacity = 256)
    {
        if (cacheCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(cacheCapacity));
        _capacity = cacheCapacity;
    }

    /// <summary>Discards every cached split.</summary>
    public void Clear()
    {
        Enter();
        try
        {
            _cache.Clear();
            _lru.Clear();
        }
        finally
        {
            Volatile.Write(ref _active, 0);
        }
    }

    /// <summary>Resolves the same rectangles as <see cref="Layout.Split"/>. Repeated value-equal
    /// constraints reuse the exact computed plan without allocating on a cache hit.</summary>
    public void Split(Rect area, Axis axis, ReadOnlySpan<Constraint> constraints, Span<Rect> destination, SplitOptions options = default)
    {
        Enter();
        try
        {
            if (destination.Length != constraints.Length)
                throw new ArgumentException("Destination length must equal constraint count.", nameof(destination));

            var lookup = _cache.GetAlternateLookup<LayoutLookupKey>();
            if (lookup.TryGetValue(new LayoutLookupKey(area, axis, options, constraints), out var entry))
            {
                _lru.Remove(entry.Node);
                _lru.AddLast(entry.Node);
                WritePlan(area, entry.Plan, destination);
                return;
            }

            Layout.Split(area, axis, constraints, destination, options);
            var plan = new int[constraints.Length * 4];
            for (var i = 0; i < constraints.Length; i++)
            {
                var rectangle = destination[i];
                plan[i * 4] = rectangle.X - area.X;
                plan[i * 4 + 1] = rectangle.Y - area.Y;
                plan[i * 4 + 2] = rectangle.Width;
                plan[i * 4 + 3] = rectangle.Height;
            }

            var key = new LayoutKey(area, axis, options, constraints.ToArray());
            var node = _lru.AddLast(key);
            _cache[key] = new CacheEntry(plan, node);
            if (_cache.Count > _capacity)
            {
                var oldest = _lru.First!.Value;
                _lru.RemoveFirst();
                _cache.Remove(oldest);
            }
        }
        finally
        {
            Volatile.Write(ref _active, 0);
        }
    }

    private void Enter()
    {
        if (Interlocked.Exchange(ref _active, 1) != 0)
            throw new InvalidOperationException("LayoutEngine cannot be used concurrently.");
    }

    private static void WritePlan(Rect area, int[] plan, Span<Rect> destination)
    {
        for (var i = 0; i < plan.Length / 4; i++)
            destination[i] = new Rect(area.X + plan[i * 4], area.Y + plan[i * 4 + 1], plan[i * 4 + 2], plan[i * 4 + 3]);
    }

    private readonly record struct LayoutKey(Rect Area, Axis Axis, SplitOptions Options, Constraint[] Constraints);

    private readonly ref struct LayoutLookupKey(Rect area, Axis axis, SplitOptions options, ReadOnlySpan<Constraint> constraints)
    {
        public Rect Area { get; } = area;
        public Axis Axis { get; } = axis;
        public SplitOptions Options { get; } = options;
        public ReadOnlySpan<Constraint> Constraints { get; } = constraints;
    }

    private sealed class CacheEntry(int[] plan, LinkedListNode<LayoutKey> node)
    {
        public int[] Plan { get; } = plan;
        public LinkedListNode<LayoutKey> Node { get; } = node;
    }

    private sealed class LayoutKeyComparer : IEqualityComparer<LayoutKey>, IAlternateEqualityComparer<LayoutLookupKey, LayoutKey>
    {
        public bool Equals(LayoutKey x, LayoutKey y) =>
            x.Area == y.Area && x.Axis == y.Axis && x.Options == y.Options && x.Constraints.AsSpan().SequenceEqual(y.Constraints);

        public int GetHashCode(LayoutKey key) => Combine(key.Area, key.Axis, key.Options, key.Constraints);

        public bool Equals(LayoutLookupKey alternate, LayoutKey other) =>
            alternate.Area == other.Area && alternate.Axis == other.Axis && alternate.Options == other.Options && alternate.Constraints.SequenceEqual(other.Constraints);

        public int GetHashCode(LayoutLookupKey alternate) => Combine(alternate.Area, alternate.Axis, alternate.Options, alternate.Constraints);

        public LayoutKey Create(LayoutLookupKey alternate) =>
            new(alternate.Area, alternate.Axis, alternate.Options, alternate.Constraints.ToArray());

        private static int Combine(Rect area, Axis axis, SplitOptions options, ReadOnlySpan<Constraint> constraints)
        {
            var hash = new HashCode();
            hash.Add(area);
            hash.Add(axis);
            hash.Add(options);
            foreach (var constraint in constraints) hash.Add(constraint);
            return hash.ToHashCode();
        }
    }
}
/// <summary>The maximum space a retained control may occupy along each axis while measuring; a null bound means that axis is unconstrained
/// (for example inside a scrollable container).</summary>
public readonly record struct MeasureConstraint
{
    /// <summary>The maximum width available, or null if the width axis is unbounded.</summary>
    public double? MaxWidth { get; }
    /// <summary>The maximum height available, or null if the height axis is unbounded.</summary>
    public double? MaxHeight { get; }
    /// <summary>Creates a measure constraint with the given bounds.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxWidth"/> or <paramref name="maxHeight"/> is negative, <see cref="double.NaN"/> or positive infinity.</exception>
    public MeasureConstraint(double? maxWidth, double? maxHeight) { if (maxWidth is < 0 || maxWidth is double.NaN || double.IsPositiveInfinity(maxWidth ?? 0) || maxHeight is < 0 || maxHeight is double.NaN || double.IsPositiveInfinity(maxHeight ?? 0)) throw new ArgumentOutOfRangeException(); MaxWidth = maxWidth; MaxHeight = maxHeight; }
}
/// <summary>The finite, nonnegative intrinsic size a retained control reports back from measuring.</summary>
public readonly record struct DesiredSize
{
    /// <summary>The measured width, in cells.</summary>
    public double Width { get; }
    /// <summary>The measured height, in cells.</summary>
    public double Height { get; }
    /// <summary>Creates a desired size from the given dimensions.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is not finite or is negative.</exception>
    public DesiredSize(double width, double height) { if (!double.IsFinite(width) || width < 0 || !double.IsFinite(height) || height < 0) throw new ArgumentOutOfRangeException(); Width = width; Height = height; }
}
/// <summary>How a retained control and its children participate in layout.</summary>
public enum Display
{
    /// <summary>Lay out children with the flexbox-derived flex algorithm along <see cref="LayoutStyle.FlexDirection"/>.</summary>
    Flex,
    /// <summary>Lay out children in a declarative row/column grid.</summary>
    Grid,
    /// <summary>Remove the control and its children from layout and painting entirely.</summary>
    None
}
/// <summary>The main axis and direction along which a <see cref="Display.Flex"/> container arranges its children.</summary>
public enum FlexDirection
{
    /// <summary>Arrange children left to right.</summary>
    Row,
    /// <summary>Arrange children top to bottom.</summary>
    Column,
    /// <summary>Arrange children right to left.</summary>
    RowReverse,
    /// <summary>Arrange children bottom to top.</summary>
    ColumnReverse
}
/// <summary>The retained-mode layout properties a control exposes: display mode, flex participation, explicit sizing and spacing.</summary>
public sealed record LayoutStyle
{
    /// <summary>How this control and its children participate in layout. Defaults to <see cref="Display.Flex"/>.</summary>
    public Display Display { get; init; } = Display.Flex;
    /// <summary>The main axis for a <see cref="Display.Flex"/> container. Defaults to <see cref="FlexDirection.Column"/>.</summary>
    public FlexDirection FlexDirection { get; init; } = FlexDirection.Column;
    /// <summary>How much this control grows to absorb leftover main-axis space relative to its flex siblings. Defaults to 0.</summary>
    public double FlexGrow { get; init; }
    /// <summary>How much this control shrinks when siblings overflow the main axis, relative to its flex siblings. Defaults to 1.</summary>
    public double FlexShrink { get; init; } = 1;
    /// <summary>An explicit width in cells, or null to size from content and flex.</summary>
    public double? Width { get; init; }
    /// <summary>An explicit height in cells, or null to size from content and flex.</summary>
    public double? Height { get; init; }
    /// <summary>Space reserved inside this control's own bounds, between its edge and its children. Honoured by <see cref="Row"/>, <see cref="Column"/> and <see cref="ScrollView"/>; other containers ignore it.</summary>
    public Insets Padding { get; init; }
    /// <summary>Space reserved outside this control's bounds, between it and its siblings. Honoured when the parent is a <see cref="Row"/>, <see cref="Column"/> or <see cref="ScrollView"/>; other containers ignore it.</summary>
    public Insets Margin { get; init; }
    /// <summary>The fixed spacing inserted between consecutive children along the main axis.</summary>
    public int Gap { get; init; }
}
