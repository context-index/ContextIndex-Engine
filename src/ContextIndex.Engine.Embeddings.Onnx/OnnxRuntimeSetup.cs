// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>ONNX Runtime as the package sets it up, for an application that also creates sessions of its own.</summary>
public static class OnnxRuntimeSetup
{
    /// <summary>
    /// Switches the telemetry of ONNX Runtime off and checks its native library, as the package does before each of its own sessions. Call it
    /// directly before every <c>new InferenceSession(…)</c> of the application: ONNX Runtime can switch its events on again. It loads no model.
    /// </summary>
    /// <remarks>
    /// The switches are environment variables of the whole process and a call of ONNX Runtime; what a build ignores is in the README of the
    /// package. The library is not checked when the application has its own resolver for ONNX Runtime or used ONNX Runtime before the first call.
    /// </remarks>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingRuntimeMissing"/> or <see cref="EngineMessageCodes.EmbeddingRuntimeTooOld"/>: there is no native
    /// library that can be used. A session would fail, too.
    /// </exception>
    public static void Prepare()
    {
        try
        {
            OnnxTelemetry.DisableEvents();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TypeInitializationException)
        {
            throw OnnxEmbeddingProvider.Unusable(exception);
        }
    }
}
