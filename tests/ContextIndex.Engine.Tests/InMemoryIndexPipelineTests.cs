// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>The pipeline over the in-memory store: emulated sweep and emulated streamed write.</summary>
public sealed class InMemoryIndexPipelineTests : IndexPipelineTests<InMemoryStoreFactory>;
