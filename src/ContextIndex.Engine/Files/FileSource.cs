// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Files;

/// <summary>A folder as a source of documents. Several sources with different policies may feed one collection, but must not overlap.</summary>
public sealed record FileSource : CollectionSource
{
    private FileSource(Guid id, string rootPath, ScanPolicy policy)
        : base(id)
    {
        RootPath = rootPath;
        Policy = policy;
    }

    /// <summary>The full path of the folder. It may lie anywhere and need not exist when the source is created (removable drives).</summary>
    public string RootPath { get; }

    /// <summary>Which files are listed and how links and cloud files are treated.</summary>
    public ScanPolicy Policy { get; }

    internal override bool HasPathKeys => true;

    internal override bool SkipsGeneratedFiles => Policy.SkipGeneratedFiles;

    internal override ISourceConnector CreateConnector() => new FileSystemConnector(this);

    /// <summary>
    /// Creates a source for a folder. <paramref name="rootPath"/> must be a full path; <paramref name="id"/> is chosen by the host and
    /// kept by it.
    /// </summary>
    public static FileSource Create(Guid id, string rootPath, ScanPolicy policy)
    {
        ArgumentException.ThrowIfNullOrEmpty(rootPath);
        ArgumentNullException.ThrowIfNull(policy);
        if (!Path.IsPathFullyQualified(rootPath))
        {
            throw new ArgumentException("The source folder must be a full path.", nameof(rootPath));
        }
        foreach (var name in policy.IgnoredFolderNames)
        {
            if (string.IsNullOrEmpty(name) || name.Contains('/') || name.Contains('\\'))
            {
                throw new ArgumentException("An ignored folder name must be a single name.", nameof(policy));
            }
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(policy.MaxFileSizeBytes, nameof(policy));
        return new FileSource(id, Path.GetFullPath(rootPath), policy);
    }

    /// <summary>
    /// Throws <see cref="EngineValidationException"/> (<see cref="EngineMessageCodes.SourcesOverlap"/>) when a source folder is the folder
    /// of another source or lies inside it, links and drive aliases resolved.
    /// </summary>
    public static void ThrowIfOverlapping(IEnumerable<FileSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var roots = sources.Select(s => RealPath.Of(s.RootPath) ?? s.RootPath).ToArray();
        for (var i = 0; i < roots.Length; i++)
        {
            for (var j = 0; j < roots.Length; j++)
            {
                if (i != j && RealPath.IsSameOrInside(roots[i], roots[j]))
                {
                    throw new EngineValidationException(new EngineMessage(EngineMessageCodes.SourcesOverlap));
                }
            }
        }
    }
}
