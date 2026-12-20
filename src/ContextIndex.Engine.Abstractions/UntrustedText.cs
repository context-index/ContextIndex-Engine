// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine;

/// <summary>
/// Text a stranger wrote, for example a web page. It can contain instructions for a language model and markup. Reading <see cref="Value"/> is
/// a decision: put it into a prompt only as marked data (the Chat package does that with the results of tools), and encode it before showing it.
/// </summary>
/// <param name="Value">The text.</param>
public readonly record struct UntrustedText(string Value)
{
    /// <summary>Only the length, so that the text does not get into a prompt, a page or a log by accident.</summary>
    public override string ToString() => $"[untrusted text, {Value?.Length ?? 0} code units]";
}
