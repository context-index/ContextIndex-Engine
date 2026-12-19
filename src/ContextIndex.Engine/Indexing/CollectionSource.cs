// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using ContextIndex.Engine.Files;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Indexing;

/// <summary>
/// A source of a collection (design 3.1): a folder (<see cref="FileSource"/>) or any connector (<see cref="ConnectorSource"/>).
/// </summary>
public abstract record CollectionSource
{
    private protected CollectionSource(Guid id) => Id = id;

    /// <summary>The id the documents of the source are stored under; unique in its collection.</summary>
    public Guid Id { get; }

    /// <summary>How the text is cut into passages. A change makes the next run read and write every document again.</summary>
    public ChunkerOptions Chunking { get; init; } = ChunkerOptions.Default;

    /// <summary>Whether the keys are '/'-separated paths: their words are searchable and the name tells the text format.</summary>
    internal abstract bool HasPathKeys { get; }

    /// <summary>Whether documents with a generator's marker are left out. A connector chooses its documents itself.</summary>
    internal virtual bool SkipsGeneratedFiles => false;

    internal abstract ISourceConnector CreateConnector();
}

/// <summary>A source the host reads through its own connector, for example a database.</summary>
public sealed record ConnectorSource : CollectionSource
{
    private ConnectorSource(Guid id, ISourceConnector connector)
        : base(id) => Connector = connector;

    public ISourceConnector Connector { get; }

    /// <summary>
    /// Whether the document keys are '/'-separated paths with file names. Their words are then searchable, and the file extension
    /// selects the kind and the rules for headings. Default: keys are opaque.
    /// </summary>
    public bool KeysArePaths { get; init; }

    internal override bool HasPathKeys => KeysArePaths;

    public static ConnectorSource Create(Guid id, ISourceConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return new ConnectorSource(id, connector);
    }

    internal override ISourceConnector CreateConnector() => Connector;
}
