// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// A command that starts a program whose <c>Main</c> calls <see cref="OnnxHelper.RunIfRequested"/> first. <see cref="OnnxModelPreparation"/>
/// appends its own argument.
/// </summary>
/// <param name="FileName">The full path of the executable.</param>
/// <param name="Arguments">Arguments before that of the preparation.</param>
public sealed record OnnxHelperCommand(string FileName, IReadOnlyList<string> Arguments)
{
    /// <summary>
    /// The executable of this app, for self-contained and single-file apps. Its <c>Main</c> must call <see cref="OnnxHelper.RunIfRequested"/>
    /// before anything else; otherwise a second instance of the app starts for every preparation.
    /// </summary>
    public static OnnxHelperCommand ThisApplication =>
        new(Environment.ProcessPath ?? throw new InvalidOperationException("The path of the running executable is not known."), []);

    /// <summary>This assembly, run by the .NET host of the app with the app's own runtime configuration and libraries.</summary>
    internal static OnnxHelperCommand DotnetHost() => DotnetHostCommand.For(typeof(OnnxHelperCommand).Assembly) is var (host, arguments)
        ? new OnnxHelperCommand(host, arguments)
        : throw new InvalidOperationException(
            "The app does not run on an installed .NET host. Set ModelPreparationOptions.Helper to OnnxHelperCommand.ThisApplication and call "
            + "OnnxHelper.RunIfRequested at the beginning of Main.");
}
