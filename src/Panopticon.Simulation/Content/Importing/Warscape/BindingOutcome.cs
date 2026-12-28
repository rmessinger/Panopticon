#nullable enable

using System;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>A bound value, or null with the stable reason the binding stopped. Reasons name what is missing.</summary>
internal sealed record BindingOutcome<T>(T? Value, string? Reason) where T : class
{
    public bool IsBound => Value is not null;

    public static BindingOutcome<T> Bound(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new BindingOutcome<T>(value, null);
    }

    public static BindingOutcome<T> Missing(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        return new BindingOutcome<T>(null, reason);
    }
}
