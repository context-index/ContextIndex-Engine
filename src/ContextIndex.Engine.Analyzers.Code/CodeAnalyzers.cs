// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Analyzers.Code.CSharp;
using ContextIndex.Engine.Analyzers.Code.TreeSitter;

namespace ContextIndex.Engine.Analyzers.Code;

/// <summary>Limits of the code analyzers (design 3.11, N4).</summary>
public sealed record CodeAnalyzerOptions
{
    /// <summary>A larger file is indexed as plain text, without the names of its declarations.</summary>
    public long MaxFileBytes { get; init; } = 2 * 1024 * 1024;

    /// <summary>
    /// A file is refused when the memory of the process grows by more than this while the native parser of TreeSitter reads it. Other work in
    /// the process counts too, because native memory cannot be measured for one parser.
    /// </summary>
    public long MaxParserMemoryBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>
    /// A file is refused when the native parser of TreeSitter works longer than this on it. Ordinary files take milliseconds; a few contents,
    /// such as one line of a million quotation marks, take time that grows with the square of their size. A TypeScript file or a C header that
    /// is read with a second grammar has the time once more for it.
    /// </summary>
    public TimeSpan MaxParserTime { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// The analyzers of this package: C#, SQL, Dart, TypeScript, JavaScript, Python, Java, Go, Rust, PHP, Ruby, C, C++, Mermaid, JSON, TOML, INI,
/// <c>go.mod</c>, MSBuild projects, solutions and <c>pom.xml</c>. The indexed text is always the source text; the analyzers add its structure.
/// </summary>
public static class CodeAnalyzers
{
    /// <summary>All analyzers with the default limits.</summary>
    public static IReadOnlyList<IDocumentAnalyzer> Default { get; } = Create();

    /// <summary>
    /// The analyzers with other limits. A language whose native library is missing on this machine gets no analyzer: the engine then reads its
    /// files as plain text, and again when the library is there.
    /// </summary>
    /// <param name="options">Null: the defaults.</param>
    public static IReadOnlyList<IDocumentAnalyzer> Create(CodeAnalyzerOptions? options = null)
    {
        options ??= new CodeAnalyzerOptions();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxFileBytes, nameof(options));
        // The text is held in one string and once more as bytes.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxFileBytes, 256L * 1024 * 1024, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxParserMemoryBytes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxParserMemoryBytes, 1L << 50, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.MaxParserTime, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxParserTime, TimeSpan.FromDays(1), nameof(options));
        return
        [
            new CSharpAnalyzer(options), new SqlAnalyzer(options), new DartAnalyzer(options), new MermaidAnalyzer(options), new JsonAnalyzer(options),
            new SectionAnalyzer(options), new XmlManifestAnalyzer(options),
            .. SyntaxRules.All.Where(rules => rules.Grammars.All(name => Grammar.Find(name) is not null)).Select(rules => new TreeSitterAnalyzer(rules, options)),
        ];
    }
}
