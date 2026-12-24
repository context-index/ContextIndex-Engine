// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine;
using ContextIndex.Engine.Facts;

namespace ContextIndex.Samples.Facts;

/// <summary>
/// Reads what the kitchen files state: the title declares a recipe or a supplier, "- uses X" relates a recipe to an ingredient, and "- sells X"
/// declares the ingredient and relates the supplier to it. The kinds and the keys are this program's; the engine knows none of them.
/// </summary>
public sealed class KitchenFacts : IFactExtractor
{
    /// <inheritdoc/>
    public string Id => "kitchen";

    /// <summary>Change it when the same text gives other facts: the next run then reads the files again and keeps passages and vectors.</summary>
    public string Version => "1";

    /// <inheritdoc/>
    public bool Reads(string kind) => kind == "markdown";

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<DocumentFact>> ExtractAsync(FactDocument document, CancellationToken cancellationToken = default)
    {
        var facts = new List<DocumentFact>();
        string? owner = null;
        var number = 0;
        foreach (var line in document.Text.ReplaceLineEndings("\n").Split('\n'))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var place = new LineRange(++number, number);
            if (owner is null && line.StartsWith("# ", StringComparison.Ordinal))
            {
                var kind = document.CollectionId == "recipes" ? "recipe" : "supplier";
                owner = Key(kind, line[2..]);
                facts.Add(new DocumentFact(kind, owner) { Name = line[2..], Lines = place });
            }
            else if (owner is not null && line.StartsWith("- uses ", StringComparison.Ordinal))
            {
                facts.Add(new DocumentFact("uses", owner) { Target = Key("ingredient", line[7..]), Lines = place });
            }
            else if (owner is not null && line.StartsWith("- sells ", StringComparison.Ordinal))
            {
                var ingredient = Key("ingredient", line[8..]);
                facts.Add(new DocumentFact("ingredient", ingredient) { Name = line[8..], Lines = place });
                facts.Add(new DocumentFact("sells", owner) { Target = ingredient, Lines = place });
            }
        }
        return ValueTask.FromResult<IReadOnlyList<DocumentFact>>(facts);
    }

    private static string Key(string kind, string name) => kind + "/" + name.Trim().ToLowerInvariant().Replace(' ', '-');
}
