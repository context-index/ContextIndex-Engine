// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>The pipeline over the in-memory store: emulated sweep and emulated streamed write.</summary>
public sealed class InMemoryIndexPipelineTests : IndexPipelineTests<InMemoryStoreFactory>;
