using System;
using System.Collections.Generic;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Ordered column layout of one version of a Total War DB table. Rows are decoded in column order.
/// </summary>
public sealed class DbSchema
{
    private readonly Dictionary<string, int> _columnIndices;

    /// <summary>Creates a schema for <paramref name="tableName"/> at <paramref name="version"/>.</summary>
    /// <param name="tableName">Table name, for example <c>units_tables</c>. Must not be empty.</param>
    /// <param name="version">Table version the columns belong to. Zero for tables without a version marker.</param>
    /// <param name="columns">Columns in storage order. Must not be empty and must not repeat a name.</param>
    public DbSchema(string tableName, int version, IReadOnlyList<DbColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(tableName);
        if (tableName.Length == 0)
        {
            throw new ArgumentException("Table name must not be empty.", nameof(tableName));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(version);
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count == 0)
        {
            throw new ArgumentException("Table schema must have at least one column.", nameof(columns));
        }

        _columnIndices = new Dictionary<string, int>(columns.Count, StringComparer.Ordinal);
        var copy = new DbColumn[columns.Count];
        for (var index = 0; index < copy.Length; index++)
        {
            var column = columns[index];
            ArgumentNullException.ThrowIfNull(column);
            ArgumentNullException.ThrowIfNull(column.Name);
            if (!_columnIndices.TryAdd(column.Name, index))
            {
                throw new ArgumentException($"Table '{tableName}' version {version} has duplicate column '{column.Name}'.", nameof(columns));
            }

            copy[index] = column;
        }

        TableName = tableName;
        Version = version;
        Columns = Array.AsReadOnly(copy);
    }

    /// <summary>Table name, for example <c>units_tables</c>.</summary>
    public string TableName { get; }

    /// <summary>Table version this schema describes.</summary>
    public int Version { get; }

    /// <summary>Columns in storage order.</summary>
    public IReadOnlyList<DbColumn> Columns { get; }

    /// <summary>Returns the zero-based position of <paramref name="columnName"/> in <see cref="Columns"/>.</summary>
    /// <param name="columnName">Column name, compared ordinally.</param>
    /// <exception cref="ArgumentException">The schema has no column with that name.</exception>
    public int ColumnIndex(string columnName)
    {
        ArgumentNullException.ThrowIfNull(columnName);
        if (_columnIndices.TryGetValue(columnName, out var index))
        {
            return index;
        }

        throw new ArgumentException($"Table '{TableName}' version {Version} has no column '{columnName}'.", nameof(columnName));
    }
}
