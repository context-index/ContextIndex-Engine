// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Analyzers.Pdf;

/// <summary>The entry point of the helper process when the .NET host starts this assembly.</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (PdfHelper.RunIfRequested(args))
        {
            return 0;
        }
        Console.Error.WriteLine("This is the PDF helper of ContextIndex Engine. The engine starts it.");
        return 1;
    }
}
