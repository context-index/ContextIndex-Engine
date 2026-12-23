// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings;

/// <summary>
/// What the file of a provider library says about telemetry of its own, which the switches of ONNX Runtime itself do not reach. Later versions
/// can add states.
/// </summary>
public enum EmbeddingLibraryTelemetry
{
    /// <summary>The file has no sign of telemetry that the engine knows. That is not a proof.</summary>
    NotFound,

    /// <summary>The file has telemetry and reads the switches the engine sets before it loads the library.</summary>
    SwitchedOff,

    /// <summary>
    /// The file has signs of telemetry, and it does not read a switch the engine knows. The library can record or send data: the application
    /// decides whether it uses the library and what it tells its users.
    /// </summary>
    NotSwitchedOff,
}
