#nullable enable

using System.Collections.Generic;
using Panopticon.Content.Importing;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// One artillery piece resolved from a unit row through its gun type. <see cref="Lods"/> is ordered, and the first entry
/// is LOD 1. <see cref="Slots"/> holds every bound animation slot, and <see cref="UnboundSlots"/> the optional slots that
/// did not bind, with the reason for each.
/// </summary>
internal sealed record WarscapeArtilleryBinding(
    string UnitKey,
    string GunType,
    string Model,
    string TextureDirectory,
    IReadOnlyList<BoundFile> Lods,
    string GunAnimationsTable,
    IReadOnlyDictionary<string, ClipSlotBinding> Slots,
    IReadOnlyDictionary<string, string> UnboundSlots,
    string DestructionKey,
    string DestructionTextureDirectory,
    BoundFile DestructionAnimation);

/// <summary>The destroyed piece: its model and the embedded clip that animates it.</summary>
internal sealed record WarscapeDestructionPiece(ImportedModel Model, ImportedAnimation Animation);
