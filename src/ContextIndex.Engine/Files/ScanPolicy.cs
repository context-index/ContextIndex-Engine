// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Files;

/// <summary>What to do with files of a cloud drive whose content is not on the disk.</summary>
public enum CloudPlaceholderMode
{
    /// <summary>List them like other files; reading one downloads it.</summary>
    Index,

    /// <summary>Leave them out and report them as skipped.</summary>
    Skip,
}

/// <summary>What to do with a link to a file or folder.</summary>
public enum LinkMode
{
    /// <summary>Never go through the link; it is reported as skipped.</summary>
    Skip,

    /// <summary>Follow the link when its final target lies inside the source folder.</summary>
    WithinRoot,

    /// <summary>
    /// Follow the link wherever it leads. A link back to a folder it was reached through is never followed, and a folder that is reached
    /// through more than 16 links is listed 16 times.
    /// </summary>
    Follow,
}

/// <summary>
/// Which files a <see cref="FileSource"/> lists. Start from <see cref="Code"/> or <see cref="Documents"/> and change it with
/// <c>with</c>. Files that typically hold secrets (<c>.env</c>, private keys, credential files) and the folder <c>.git</c> are never listed.
/// </summary>
public sealed record ScanPolicy
{
    /// <summary>256 MB, the default size limit of ContextIndex.</summary>
    public const long DefaultMaxFileSizeBytes = 256L * 1024 * 1024;

    /// <summary>Source code, build and configuration files and read-me files, without build output, dependencies and generated files.</summary>
    public static ScanPolicy Code { get; } = new()
    {
        Extensions =
        [
            .. SourceLanguages.All.Where(l => l.Group == LanguageGroup.Dedicated).SelectMany(l => l.Extensions),
            .. SourceLanguages.All.Where(l => l.Group != LanguageGroup.Dedicated).SelectMany(l => l.Extensions),
            ".md", ".markdown", ".txt",
        ],
        WellKnownFiles = true,
        IgnoredFolderNames =
        [
            ".git", ".vs", ".idea", ".vscode", "bin", "obj", "node_modules", ".dart_tool", "build", "dist", "out", "target", "coverage",
            "TestResults", "__pycache__", ".venv", "venv", ".tox", ".mypy_cache", ".pytest_cache", ".next", ".nuxt", ".svelte-kit", ".turbo",
            ".parcel-cache", ".gradle", ".terraform", "vendor", "Pods",
        ],
        IgnoreGlobs =
        [
            // The folders of NuGet's packages.config restore (Name.1.2.3), not the members of a monorepo in packages/.
            "**/packages/*.[0-9]*.[0-9]*/", "*.egg-info/",
            "*.min.js", "*.min.css", "*.g.cs", "*.g.i.cs", "*.designer.cs", "*.Designer.cs", "*.generated.cs", "*.g.dart",
            "*.freezed.dart", "*.mocks.dart", "*.lock", "package-lock.json", "pubspec.lock", "*.map",
            "*.bundle.js", "*.chunk.js", "*.pb.go", "*_pb2.py", "*_pb2_grpc.py", "pnpm-lock.yaml", "go.sum",
        ],
    };

    /// <summary>Documentation, books and office files. Only version control and system folders are left out: a folder named <c>bin</c> is listed.</summary>
    public static ScanPolicy Documents { get; } = new()
    {
        Extensions =
        [
            ".md", ".markdown", ".txt", ".html", ".htm", ".mmd", ".mermaid", ".svg", ".sql",
            ".pdf", ".docx", ".pptx", ".xlsx", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp",
        ],
        IgnoredFolderNames =
        [
            ".git", ".svn", "$RECYCLE.BIN", "System Volume Information", ".Trashes", ".Spotlight-V100", ".fseventsd",
        ],
        SkipGeneratedFiles = false,
    };

    /// <summary>File extensions to list, with or without the leading dot, compared without case. Empty: every file.</summary>
    public IReadOnlyList<string> Extensions { get; init; } = [];

    /// <summary>
    /// Also list build files known by name (<c>Dockerfile</c>, <c>Makefile</c>) and scripts without extension in script folders.
    /// </summary>
    public bool WellKnownFiles { get; init; }

    /// <summary>Folders left out at any depth, by exact name (compared without case on Windows).</summary>
    public IReadOnlyList<string> IgnoredFolderNames { get; init; } = [];

    /// <summary>
    /// Patterns in the syntax of <c>.gitignore</c>, relative to the source folder, applied after <see cref="IgnoredFolderNames"/>; later
    /// patterns win. An invalid pattern is reported as a notice of the scan (its line is the position in this list).
    /// </summary>
    public IReadOnlyList<string> IgnoreGlobs { get; init; } = [];

    /// <summary>
    /// Whether the <c>.gitignore</c> files in the source folder leave out files, also without a Git repository. One that is a link or larger
    /// than 512 KB is not applied but reported, and so are more than 50,000 patterns of all files together.
    /// </summary>
    public bool RespectGitIgnore { get; init; } = true;

    /// <summary>Larger files are not listed but reported as skipped, and refused when they grow after the scan.</summary>
    public long MaxFileSizeBytes { get; init; } = DefaultMaxFileSizeBytes;

    /// <summary>
    /// Leave out text files that name a generator near their beginning (<c>@generated</c>, <c>&lt;auto-generated&gt;</c>); they are
    /// reported with <see cref="EngineMessageCodes.DocumentGenerated"/>. A change makes the next run read every document again.
    /// Default: true; false in <see cref="Documents"/>, where such a marker is usually a part of the text.
    /// </summary>
    public bool SkipGeneratedFiles { get; init; } = true;

    /// <summary>What to do with files whose content is only in the cloud.</summary>
    public CloudPlaceholderMode CloudPlaceholders { get; init; } = CloudPlaceholderMode.Index;

    /// <summary>What to do with symbolic links.</summary>
    public LinkMode SymbolicLinks { get; init; } = LinkMode.Skip;

    /// <summary>Windows junctions and mounted folders.</summary>
    public LinkMode Junctions { get; init; } = LinkMode.Skip;
}
