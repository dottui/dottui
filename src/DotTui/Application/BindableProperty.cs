// SPDX-License-Identifier: MIT

namespace DotTui;

/// <summary>A typed, reflection-free handle on one settable property of a <see cref="Control"/>. By convention a bindable property <c>Foo</c> of a control is exposed as a <c>public static readonly</c> field named <c>FooProperty</c> on the class that declares <c>Foo</c>. A descriptor is one-way (state to control) unless it is the subtype <see cref="TwoWayBindableProperty{TOwner,TValue}"/>. Binding through a descriptor applies values with no reflection and no property-name strings, so it is safe under trimming and native AOT and can be emitted by a compile-time generator.</summary>
/// <typeparam name="TOwner">The control type that declares the property.</typeparam>
/// <typeparam name="TValue">The property's value type.</typeparam>
public class BindableProperty<TOwner, TValue> where TOwner : Control
{
    private readonly Action<TOwner, TValue> _setter;

    /// <summary>Creates a descriptor around <paramref name="setter"/>.</summary>
    /// <param name="setter">Assigns the property on a control.</param>
    /// <exception cref="ArgumentNullException"><paramref name="setter"/> is null.</exception>
    public BindableProperty(Action<TOwner, TValue> setter)
    {
        ArgumentNullException.ThrowIfNull(setter);
        _setter = setter;
    }

    /// <summary>Assigns <paramref name="value"/> to the property on <paramref name="owner"/>.</summary>
    /// <param name="owner">The control to update.</param>
    /// <param name="value">The value to assign.</param>
    public void SetValue(TOwner owner, TValue value) => _setter(owner, value);
}

/// <summary>A <see cref="BindableProperty{TOwner,TValue}"/> whose control raises a change event, so a binding can also write the control's value back to its source.</summary>
/// <typeparam name="TOwner">The control type that declares the property.</typeparam>
/// <typeparam name="TValue">The property's value type.</typeparam>
public sealed class TwoWayBindableProperty<TOwner, TValue> : BindableProperty<TOwner, TValue> where TOwner : Control
{
    private readonly Func<TOwner, TValue> _getter;
    private readonly Action<TOwner, Action<TValue>> _subscribe, _unsubscribe;

    /// <summary>Creates a two-way descriptor.</summary>
    /// <param name="setter">Assigns the property on a control.</param>
    /// <param name="getter">Reads the property back from a control; used to detect a value the control coerced without raising its change event.</param>
    /// <param name="subscribe">Adds a handler to the control's change event.</param>
    /// <param name="unsubscribe">Removes a handler from the control's change event.</param>
    /// <exception cref="ArgumentNullException">Any argument is null.</exception>
    public TwoWayBindableProperty(Action<TOwner, TValue> setter, Func<TOwner, TValue> getter, Action<TOwner, Action<TValue>> subscribe, Action<TOwner, Action<TValue>> unsubscribe) : base(setter)
    {
        ArgumentNullException.ThrowIfNull(getter);
        ArgumentNullException.ThrowIfNull(subscribe);
        ArgumentNullException.ThrowIfNull(unsubscribe);
        _getter = getter;
        _subscribe = subscribe;
        _unsubscribe = unsubscribe;
    }

    /// <summary>Reads the property's current value from <paramref name="owner"/>.</summary>
    /// <param name="owner">The control to read.</param>
    /// <returns>The current value.</returns>
    public TValue GetValue(TOwner owner) => _getter(owner);

    /// <summary>Subscribes <paramref name="handler"/> to changes of the property on <paramref name="owner"/>.</summary>
    /// <param name="owner">The control to observe.</param>
    /// <param name="handler">Receives the new value on every change.</param>
    public void Subscribe(TOwner owner, Action<TValue> handler) => _subscribe(owner, handler);

    /// <summary>Removes a handler added by <see cref="Subscribe"/>.</summary>
    /// <param name="owner">The control being observed.</param>
    /// <param name="handler">The handler to remove.</param>
    public void Unsubscribe(TOwner owner, Action<TValue> handler) => _unsubscribe(owner, handler);
}
