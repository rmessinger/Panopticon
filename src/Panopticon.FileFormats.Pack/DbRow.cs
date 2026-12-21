using System;
using System.Collections.Generic;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// One decoded row of a DB table. Values follow the column order of <see cref="Schema"/>.
/// </summary>
public sealed class DbRow
{
    private readonly object?[] _values;

    internal DbRow(DbSchema schema, object?[] values)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length != schema.Columns.Count)
        {
            throw new ArgumentException($"Row has {values.Length} values for {schema.Columns.Count} columns.", nameof(values));
        }

        Schema = schema;
        _values = values;
    }

    /// <summary>Schema that describes the columns of this row.</summary>
    public DbSchema Schema { get; }

    /// <summary>Decoded values in column order: <see cref="bool"/>, <see cref="int"/>, <see cref="float"/>, <see cref="string"/>, or <c>null</c> for an absent optional string.</summary>
    public IReadOnlyList<object?> Values => _values;

    /// <summary>Decoded value at <paramref name="columnIndex"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="columnIndex"/> is outside the column range.</exception>
    public object? this[int columnIndex]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(columnIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(columnIndex, _values.Length);
            return _values[columnIndex];
        }
    }

    /// <summary>Decoded value of the column named <paramref name="columnName"/>.</summary>
    /// <exception cref="ArgumentException">The schema has no column with that name.</exception>
    public object? this[string columnName] => this[Schema.ColumnIndex(columnName)];

    /// <summary>Decoded value at <paramref name="columnIndex"/> cast to <typeparamref name="T"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="columnIndex"/> is outside the column range.</exception>
    /// <exception cref="InvalidCastException">The stored value is not a <typeparamref name="T"/>.</exception>
    public T Get<T>(int columnIndex)
    {
        object? value = this[columnIndex];
        return (T)value!;
    }

    /// <summary>Decoded value of the column named <paramref name="columnName"/> cast to <typeparamref name="T"/>.</summary>
    /// <exception cref="ArgumentException">The schema has no column with that name.</exception>
    /// <exception cref="InvalidCastException">The stored value is not a <typeparamref name="T"/>.</exception>
    public T Get<T>(string columnName) => Get<T>(Schema.ColumnIndex(columnName));
}
