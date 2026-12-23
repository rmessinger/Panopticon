namespace Panopticon.FileFormats.Pack;

/// <summary>One column of a table schema: its name and storage type.</summary>
/// <param name="Name">Column name as it appears in the schema, compared ordinally.</param>
/// <param name="Type">Storage type used to decode the column in every row.</param>
public sealed record DbColumn(string Name, DbColumnType Type);
