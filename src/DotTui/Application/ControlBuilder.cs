// SPDX-License-Identifier: MIT

using DotTui.Widgets;

namespace DotTui;

/// <summary>Fluent construction of a retained <see cref="Control"/> tree: extension methods that each return the receiver, so a tree reads as nested calls. Bindings registered here are tied to the control's mount lifetime (see <see cref="Bind{TControl,TOwner,TValue}(TControl,BindableProperty{TOwner,TValue},State{TValue})"/>) and never touch the dispatcher at call time, so they can be declared before the tree is mounted. Every method uses only typed descriptors and delegates - no reflection, no property-name strings - which keeps it AOT-safe and lets a compile-time generator emit the same calls. Init-only properties (for example <see cref="LayoutStyle.Display"/>) stay in object initialisers.</summary>
public static class ControlBuilder
{
    /// <summary>Adds <paramref name="children"/> to <paramref name="parent"/> in order.</summary>
    /// <typeparam name="TControl">The parent's type.</typeparam>
    /// <param name="parent">The parent control.</param>
    /// <param name="children">The children to add, in render/layout order.</param>
    /// <returns><paramref name="parent"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parent"/> or a child is null.</exception>
    /// <exception cref="InvalidOperationException">A child already has a parent, or its key collides with a sibling's; children before the failing one stay added.</exception>
    public static TControl AddChildren<TControl>(this TControl parent, params ReadOnlySpan<Control> children) where TControl : Control
    {
        ArgumentNullException.ThrowIfNull(parent);
        foreach (var child in children) parent.Add(child);
        return parent;
    }

    /// <summary>Places <paramref name="child"/> at an explicit track span, then adds it.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="child">The child to place and add.</param>
    /// <param name="row">Zero-based first row.</param>
    /// <param name="column">Zero-based first column.</param>
    /// <param name="rowSpan">Rows spanned, at least 1.</param>
    /// <param name="columnSpan">Columns spanned, at least 1.</param>
    /// <returns><paramref name="grid"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="grid"/> or <paramref name="child"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A placement value is out of range; the child is not added.</exception>
    public static Grid AddAt(this Grid grid, Control child, int row, int column, int rowSpan = 1, int columnSpan = 1)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(child);
        grid.SetPlacement(child, row, column, rowSpan, columnSpan);
        grid.Add(child);
        return grid;
    }

    /// <summary>Assigns <paramref name="child"/> a dock edge, then adds it.</summary>
    /// <param name="dock">The dock panel.</param>
    /// <param name="child">The child to dock and add.</param>
    /// <param name="side">The edge the child docks to.</param>
    /// <returns><paramref name="dock"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="dock"/> or <paramref name="child"/> is null.</exception>
    public static Dock AddDocked(this Dock dock, Control child, DockSide side)
    {
        ArgumentNullException.ThrowIfNull(dock);
        ArgumentNullException.ThrowIfNull(child);
        dock.SetSide(child, side);
        dock.Add(child);
        return dock;
    }

    /// <summary>Merges the given values into <paramref name="control"/>'s current <see cref="Control.LayoutStyle"/>; a null argument leaves that value unchanged. <see cref="LayoutStyle.Display"/> and <see cref="LayoutStyle.FlexDirection"/> stay in object initialisers.</summary>
    /// <typeparam name="TControl">The control's type.</typeparam>
    /// <param name="control">The control to style.</param>
    /// <param name="width">Explicit width in cells.</param>
    /// <param name="height">Explicit height in cells.</param>
    /// <param name="grow">Flex grow factor.</param>
    /// <param name="shrink">Flex shrink factor.</param>
    /// <param name="padding">Inner spacing.</param>
    /// <param name="margin">Outer spacing.</param>
    /// <param name="gap">Spacing between consecutive children.</param>
    /// <returns><paramref name="control"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="control"/> is null.</exception>
    public static TControl WithLayout<TControl>(this TControl control, double? width = null, double? height = null, double? grow = null, double? shrink = null, Insets? padding = null, Insets? margin = null, int? gap = null) where TControl : Control
    {
        ArgumentNullException.ThrowIfNull(control);
        var s = control.LayoutStyle;
        control.LayoutStyle = s with
        {
            Width = width ?? s.Width,
            Height = height ?? s.Height,
            FlexGrow = grow ?? s.FlexGrow,
            FlexShrink = shrink ?? s.FlexShrink,
            Padding = padding ?? s.Padding,
            Margin = margin ?? s.Margin,
            Gap = gap ?? s.Gap,
        };
        return control;
    }

    /// <summary>Binds <paramref name="property"/> to <paramref name="source"/>, one-way. The binding is active only while <paramref name="control"/> is mounted: it is applied immediately on mount and on every remount (so a remounted control re-reads the current state), is disposed on unmount, and requests a repaint after each applied value. Added to an already-mounted control it applies at once, which must then happen on the dispatcher thread.</summary>
    /// <typeparam name="TControl">The receiver's type.</typeparam>
    /// <typeparam name="TOwner">The control type that declares the property.</typeparam>
    /// <typeparam name="TValue">The property's value type.</typeparam>
    /// <param name="control">The control to bind.</param>
    /// <param name="property">The target property.</param>
    /// <param name="source">The observed state.</param>
    /// <returns><paramref name="control"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static TControl Bind<TControl, TOwner, TValue>(this TControl control, BindableProperty<TOwner, TValue> property, State<TValue> source)
        where TControl : TOwner where TOwner : Control
        => control.Bind(property, source, static v => v);

    /// <summary>Binds <paramref name="property"/> to <paramref name="source"/>, one-way; see <see cref="Bind{TControl,TOwner,TValue}(TControl,BindableProperty{TOwner,TValue},State{TValue})"/> for the mount-lifetime rules.</summary>
    /// <typeparam name="TControl">The receiver's type.</typeparam>
    /// <typeparam name="TOwner">The control type that declares the property.</typeparam>
    /// <typeparam name="TValue">The property's value type.</typeparam>
    /// <param name="control">The control to bind.</param>
    /// <param name="property">The target property.</param>
    /// <param name="source">The observed computed value.</param>
    /// <returns><paramref name="control"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static TControl Bind<TControl, TOwner, TValue>(this TControl control, BindableProperty<TOwner, TValue> property, Computed<TValue> source)
        where TControl : TOwner where TOwner : Control
        => control.Bind(property, source, static v => v);

    /// <summary>Binds <paramref name="property"/> to <c>map(source.Value)</c>, one-way; see <see cref="Bind{TControl,TOwner,TValue}(TControl,BindableProperty{TOwner,TValue},State{TValue})"/> for the mount-lifetime rules.</summary>
    /// <typeparam name="TControl">The receiver's type.</typeparam>
    /// <typeparam name="TOwner">The control type that declares the property.</typeparam>
    /// <typeparam name="TValue">The property's value type.</typeparam>
    /// <typeparam name="TSource">The state's value type.</typeparam>
    /// <param name="control">The control to bind.</param>
    /// <param name="property">The target property.</param>
    /// <param name="source">The observed state.</param>
    /// <param name="map">Projects the state's value to the property's value.</param>
    /// <returns><paramref name="control"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static TControl Bind<TControl, TOwner, TValue, TSource>(this TControl control, BindableProperty<TOwner, TValue> property, State<TSource> source, Func<TSource, TValue> map)
        where TControl : TOwner where TOwner : Control
    {
        ArgumentNullException.ThrowIfNull(control); ArgumentNullException.ThrowIfNull(property); ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(map);
        control.AddBinding(() => Binding.Create(source, map, v => { property.SetValue(control, v); control.Invalidate(); }));
        return control;
    }

    /// <summary>Binds <paramref name="property"/> to <c>map(source.Value)</c>, one-way; see <see cref="Bind{TControl,TOwner,TValue}(TControl,BindableProperty{TOwner,TValue},State{TValue})"/> for the mount-lifetime rules.</summary>
    /// <typeparam name="TControl">The receiver's type.</typeparam>
    /// <typeparam name="TOwner">The control type that declares the property.</typeparam>
    /// <typeparam name="TValue">The property's value type.</typeparam>
    /// <typeparam name="TSource">The computed value's type.</typeparam>
    /// <param name="control">The control to bind.</param>
    /// <param name="property">The target property.</param>
    /// <param name="source">The observed computed value.</param>
    /// <param name="map">Projects the computed value to the property's value.</param>
    /// <returns><paramref name="control"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static TControl Bind<TControl, TOwner, TValue, TSource>(this TControl control, BindableProperty<TOwner, TValue> property, Computed<TSource> source, Func<TSource, TValue> map)
        where TControl : TOwner where TOwner : Control
    {
        ArgumentNullException.ThrowIfNull(control); ArgumentNullException.ThrowIfNull(property); ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(map);
        control.AddBinding(() => Binding.Create(source, map, v => { property.SetValue(control, v); control.Invalidate(); }));
        return control;
    }

    /// <summary>Escape hatch for properties with no descriptor: calls <paramref name="apply"/> with the control and the state's value. Follows the mount-lifetime rules of <see cref="Bind{TControl,TOwner,TValue}(TControl,BindableProperty{TOwner,TValue},State{TValue})"/>.</summary>
    /// <typeparam name="TControl">The receiver's type.</typeparam>
    /// <typeparam name="TSource">The state's value type.</typeparam>
    /// <param name="control">The control to bind.</param>
    /// <param name="source">The observed state.</param>
    /// <param name="apply">Applies the value to the control.</param>
    /// <returns><paramref name="control"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static TControl Bind<TControl, TSource>(this TControl control, State<TSource> source, Action<TControl, TSource> apply) where TControl : Control
    {
        ArgumentNullException.ThrowIfNull(control); ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(apply);
        control.AddBinding(() => Binding.Create(source, static v => v, v => { apply(control, v); control.Invalidate(); }));
        return control;
    }

    /// <summary>Escape hatch for properties with no descriptor: calls <paramref name="apply"/> with the control and the computed value. Follows the mount-lifetime rules of <see cref="Bind{TControl,TOwner,TValue}(TControl,BindableProperty{TOwner,TValue},State{TValue})"/>.</summary>
    /// <typeparam name="TControl">The receiver's type.</typeparam>
    /// <typeparam name="TSource">The computed value's type.</typeparam>
    /// <param name="control">The control to bind.</param>
    /// <param name="source">The observed computed value.</param>
    /// <param name="apply">Applies the value to the control.</param>
    /// <returns><paramref name="control"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static TControl Bind<TControl, TSource>(this TControl control, Computed<TSource> source, Action<TControl, TSource> apply) where TControl : Control
    {
        ArgumentNullException.ThrowIfNull(control); ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(apply);
        control.AddBinding(() => Binding.Create(source, static v => v, v => { apply(control, v); control.Invalidate(); }));
        return control;
    }

    /// <summary>Binds <paramref name="property"/> to <paramref name="source"/> in both directions. Active only while <paramref name="control"/> is mounted: on mount (and every remount) the state's value is applied to the control, so the state wins over the control's initial value; a value the control then coerces (for example a date clamped to its maximum) raises its change event and is written back to the state. While mounted, every change of the control's value is written to the state, and every change of the state is applied to the control. The binding is disposed on unmount.</summary>
    /// <typeparam name="TControl">The receiver's type.</typeparam>
    /// <typeparam name="TOwner">The control type that declares the property.</typeparam>
    /// <typeparam name="TValue">The property's value type.</typeparam>
    /// <param name="control">The control to bind.</param>
    /// <param name="property">The two-way property.</param>
    /// <param name="source">The state to synchronise with.</param>
    /// <returns><paramref name="control"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static TControl BindTwoWay<TControl, TOwner, TValue>(this TControl control, TwoWayBindableProperty<TOwner, TValue> property, State<TValue> source)
        where TControl : TOwner where TOwner : Control
        => control.BindTwoWay(property, source, static v => v, static v => v);

    /// <summary>Binds <paramref name="property"/> to <paramref name="source"/> in both directions through converters; see <see cref="BindTwoWay{TControl,TOwner,TValue}(TControl,TwoWayBindableProperty{TOwner,TValue},State{TValue})"/> for the mount-lifetime and coercion rules. An exception from <paramref name="toSource"/> propagates out of the control's change event into the input handler that raised it; one from <paramref name="toTarget"/> propagates out of the state setter.</summary>
    /// <typeparam name="TControl">The receiver's type.</typeparam>
    /// <typeparam name="TOwner">The control type that declares the property.</typeparam>
    /// <typeparam name="TValue">The property's value type.</typeparam>
    /// <typeparam name="TSource">The state's value type.</typeparam>
    /// <param name="control">The control to bind.</param>
    /// <param name="property">The two-way property.</param>
    /// <param name="source">The state to synchronise with.</param>
    /// <param name="toTarget">Converts a state value to the property's value.</param>
    /// <param name="toSource">Converts the property's value to a state value.</param>
    /// <returns><paramref name="control"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static TControl BindTwoWay<TControl, TOwner, TValue, TSource>(this TControl control, TwoWayBindableProperty<TOwner, TValue> property, State<TSource> source, Func<TSource, TValue> toTarget, Func<TValue, TSource> toSource)
        where TControl : TOwner where TOwner : Control
    {
        ArgumentNullException.ThrowIfNull(control); ArgumentNullException.ThrowIfNull(property); ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(toTarget); ArgumentNullException.ThrowIfNull(toSource);
        control.AddBinding(() => Binding.CreateTwoWay<TOwner, TSource, TValue>(control, property, source, toTarget, toSource));
        return control;
    }
}
