#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

using VariantFile = Panopticon.FileFormats.Pack.ThreeKingdomsVariantMeshDefinitionFile;

namespace Panopticon.Content.Importing.ThreeKingdoms;

/// <summary>
/// Selects one entry per slot of a THREE KINGDOMS variantmeshdefinition tree, recursing through selected references
/// and nested choices, and returns the models of the selected choices in document order.
/// </summary>
/// <remarks>
/// Each slot picks uniformly over its entries. The game data has no weight attribute, so uniform choice is an
/// inferred rule, not a measured one. Each slot draws from its own <see cref="Random"/>, seeded by
/// <see cref="Shogun2UnitVariantResolver.SelectionHash"/> of <c>(seed, unitKey, slot identity, soldierIndex)</c>, so a
/// pick does not depend on the draws of other slots.
/// Slot identity joins the enclosing segments with <c> &gt; </c>: the slot name with its 1-based ordinal among
/// same-named siblings, <c>entry N</c> for each enclosing choice, and <c>ref(definition)</c> for each traversed reference.
/// Effective attach point: the slot's own attach_point, else the effective attach point of the enclosing slot. This
/// inheritance is a selector rule, not verified against the game data.
/// </remarks>
internal static class ThreeKingdomsVariantSelector
{
    /// <summary>A selected choice with a model. Empty slots and model-less choices produce no part.</summary>
    /// <param name="ModelPath">Normalized model path as stored in the variantmeshdefinition.</param>
    /// <param name="SourceFile">Variantmeshdefinition file that holds the slot.</param>
    /// <param name="SlotIdentity">Identity of the slot, including nesting, references, and duplicate ordinal.</param>
    /// <param name="EffectiveAttachPoint">Own or inherited attach_point of the slot; null when none applies.</param>
    public sealed record Part(string ModelPath, string SourceFile, string SlotIdentity, string? EffectiveAttachPoint);

    /// <summary>
    /// A TINT, META_DATA, or mask attribute in the selected content. Nothing is applied for it; masks are reported
    /// with their raw value and no semantics.
    /// </summary>
    /// <param name="SourceFile">File that holds the instruction.</param>
    /// <param name="Location">Root, or the identity of the enclosing choice or reference.</param>
    /// <param name="Message">What was not applied or interpreted.</param>
    public sealed record Diagnostic(string SourceFile, string Location, string Message);

    /// <summary>Result of one selection. Parts are in document order.</summary>
    public sealed record Selection(IReadOnlyList<Part> Parts, IReadOnlyList<Diagnostic> Diagnostics);

    /// <summary>Selects the models of one soldier of one unit.</summary>
    /// <exception cref="FileNotFoundException">The root definition is not in the packs.</exception>
    /// <exception cref="InvalidDataException">A selected model or reference is missing, or a reference cycle is selected.</exception>
    public static Selection Select(FileSystem fileSystem, string rootDefinition, string unitKey, int seed, int soldierIndex)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDefinition);
        ArgumentNullException.ThrowIfNull(unitKey);

        var walker = new Walker(fileSystem, unitKey, seed, soldierIndex);
        walker.Run(rootDefinition);
        return new Selection(walker.Parts, walker.Diagnostics);
    }

    private static string KeyOf(string definition)
    {
        return definition.Replace('\\', '/').Trim().ToLowerInvariant();
    }

    private sealed class Walker
    {
        private readonly FileSystem _fileSystem;
        private readonly string _unitKey;
        private readonly int _seed;
        private readonly int _soldierIndex;
        private readonly Dictionary<string, VariantFile> _files = new(StringComparer.Ordinal);
        private readonly List<Part> _parts = new();
        private readonly List<Diagnostic> _diagnostics = new();

        public Walker(FileSystem fileSystem, string unitKey, int seed, int soldierIndex)
        {
            _fileSystem = fileSystem;
            _unitKey = unitKey;
            _seed = seed;
            _soldierIndex = soldierIndex;
        }

        public IReadOnlyList<Part> Parts => _parts;

        public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

        public void Run(string rootDefinition)
        {
            VariantFile root = TryLoad(rootDefinition)
                ?? throw new FileNotFoundException($"Variant mesh definition '{rootDefinition}' is not in the packs.", rootDefinition);
            ReportMasks(root.SourcePath, "root", root.Mask0, root.Mask1, root.Mask2);
            VisitNodes(root.Nodes, root.SourcePath, string.Empty, inheritedAttach: null, chain: [rootDefinition]);
        }

        private VariantFile? TryLoad(string definition)
        {
            var key = KeyOf(definition);
            if (_files.TryGetValue(key, out var cached))
            {
                return cached;
            }

            FileSystemEntry? entry = _fileSystem.GetFile(definition);
            if (entry is null)
            {
                return null;
            }

            using Stream stream = entry.Open();
            VariantFile file = VariantFile.Read(stream, entry.FilePath);
            _files[key] = file;
            return file;
        }

        private void VisitNodes(
            IReadOnlyList<VariantFile.Node> nodes,
            string source,
            string scope,
            string? inheritedAttach,
            IReadOnlyList<string> chain)
        {
            var location = scope.Length == 0 ? "root" : scope;
            foreach (VariantFile.Node node in nodes)
            {
                switch (node)
                {
                    case VariantFile.Tint tint:
                        _diagnostics.Add(new Diagnostic(
                            source,
                            location,
                            $"TINT (red {tint.Red}, green {tint.Green}, blue {tint.Blue}, random_range {tint.RandomRange}) is not applied."));
                        break;
                    case VariantFile.Metadata:
                        _diagnostics.Add(new Diagnostic(source, location, "META_DATA is not interpreted."));
                        break;
                }
            }

            var prefix = scope.Length == 0 ? string.Empty : scope + " > ";
            var ordinals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (VariantFile.Slot slot in nodes.OfType<VariantFile.Slot>())
            {
                ordinals.TryGetValue(slot.Name, out var ordinal);
                ordinal++;
                ordinals[slot.Name] = ordinal;
                VisitSlot(slot, $"{prefix}{slot.Name}#{ordinal}", source, inheritedAttach, chain);
            }
        }

        private void VisitSlot(
            VariantFile.Slot slot,
            string identity,
            string source,
            string? inheritedAttach,
            IReadOnlyList<string> chain)
        {
            if (slot.Entries.Count == 0)
            {
                return;
            }

            var effectiveAttach = slot.AttachPoint ?? inheritedAttach;
            var index = PickIndex(identity, slot.Entries.Count);
            var entryScope = $"{identity} > entry {index + 1}";
            switch (slot.Entries[index])
            {
                case VariantFile.Choice choice:
                    if (choice.Model is not null)
                    {
                        if (_fileSystem.GetFile(choice.Model) is null)
                        {
                            throw new InvalidDataException(
                                $"'{source}' slot '{identity}': selected model '{choice.Model}' is not in the packs.");
                        }

                        _parts.Add(new Part(choice.Model, source, identity, effectiveAttach));
                    }

                    ReportMasks(source, entryScope, choice.Mask0, choice.Mask1, choice.Mask2);
                    VisitNodes(choice.Nodes, source, entryScope, effectiveAttach, chain);
                    break;
                case VariantFile.Reference reference:
                    VisitReference(reference, identity, source, effectiveAttach, chain);
                    break;
            }
        }

        private void VisitReference(
            VariantFile.Reference reference,
            string identity,
            string source,
            string? effectiveAttach,
            IReadOnlyList<string> chain)
        {
            var key = KeyOf(reference.Definition);
            if (chain.Any(definition => KeyOf(definition) == key))
            {
                var path = string.Join(" -> ", chain.Append(reference.Definition));
                throw new InvalidDataException($"'{source}' slot '{identity}': reference cycle {path}.");
            }

            VariantFile file = TryLoad(reference.Definition)
                ?? throw new InvalidDataException(
                    $"'{source}' slot '{identity}': referenced definition '{reference.Definition}' is not in the packs.");
            var scope = $"{identity} > ref({key})";
            ReportMasks(file.SourcePath, scope, file.Mask0, file.Mask1, file.Mask2);
            VisitNodes(file.Nodes, file.SourcePath, scope, effectiveAttach, [.. chain, reference.Definition]);
        }

        private void ReportMasks(string source, string location, string? mask0, string? mask1, string? mask2)
        {
            AddMask(source, location, "mask0", mask0);
            AddMask(source, location, "mask1", mask1);
            AddMask(source, location, "mask2", mask2);
        }

        private void AddMask(string source, string location, string name, string? value)
        {
            if (value is not null)
            {
                _diagnostics.Add(new Diagnostic(source, location, $"{name}='{value}' is not interpreted."));
            }
        }

        private int PickIndex(string identity, int count)
        {
            var hash = Shogun2UnitVariantResolver.SelectionHash(_seed, _unitKey, identity, _soldierIndex);
            return new Random(unchecked((int)hash)).Next(count);
        }
    }
}
