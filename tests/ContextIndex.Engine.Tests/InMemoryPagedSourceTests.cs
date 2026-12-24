// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>Paged sources over the in-memory store: emulated sweep.</summary>
public sealed class InMemoryPagedSourceTests : PagedSourceTests<InMemoryStoreFactory>;

/// <summary>Paged sources with encrypted keys and meta values: the stored cursor too.</summary>
public sealed class FullyProtectedInMemoryPagedSourceTests : PagedSourceTests<FullyProtectedStoreFactory<InMemoryStoreFactory>>;
