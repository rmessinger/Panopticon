#nullable enable

using System;
using System.Collections.Generic;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Content.Importing.MapSources;

/// <summary>
/// Proof value that a <see cref="MapInterchange"/> passed <see cref="MapInterchangeValidator"/>.
/// The factory is the only way to create one and throws <see cref="MapImportException"/> carrying
/// every finding; consumers of the wrapper never re-validate. Validated state travels with the
/// value instead of cached or static state: the model's collections stay mutable by callers, so a
/// wrapper certifies exactly the instance handed to the factory.
/// </summary>
internal sealed class ValidatedMapInterchange
{
    private ValidatedMapInterchange(MapInterchange model)
    {
        Model = model;
    }

    public MapInterchange Model { get; }

    public static ValidatedMapInterchange Create(MapInterchange model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var diagnostics = MapInterchangeValidator.Validate(model);

        if (diagnostics.Count > 0)
        {
            throw new MapImportException(diagnostics);
        }

        return new ValidatedMapInterchange(model);
    }
}
