// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Files;

/// <summary>
/// Lists and reads the files of a folder. The key of a file is its path relative to the source folder, '/'-separated and otherwise exactly
/// as the file system reports it. The change token is made of modification time and size, so an unchanged file is never opened.
/// </summary>
public sealed class FileSystemConnector : ISourceConnector
{
    private readonly FileSource _source;
    private readonly ScanPolicy _policy;
    private readonly HashSet<string> _extensions;

    /// <summary>Creates a connector for a folder.</summary>
    public FileSystemConnector(FileSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _policy = source.Policy;
        _extensions = new HashSet<string>(
            _policy.Extensions.Select(e => e.Trim()).Select(e => e.StartsWith('.') ? e : "." + e), StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc/>
    public string Id => "filesystem";

    /// <inheritdoc/>
    public ValueTask<SourceScan> ScanAsync(CancellationToken cancellationToken = default) =>
        new(Task.Run(() => new Scan(this, cancellationToken).Run(), cancellationToken));

    /// <summary>
    /// Opens a file for reading. The checks of the scan are repeated on the open file: one that was replaced by a link the policy does not
    /// follow, or that grew beyond the size limit, is refused.
    /// </summary>
    public async ValueTask<SourceContent> ReadAsync(SourceEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return SourceContent.FromStream(await Task.Run(() => Open(entry.Key), cancellationToken));
    }

    internal static string ChangeTokenOf(DateTime modifiedUtc, long length) =>
        string.Create(CultureInfo.InvariantCulture, $"mtime-size:{modifiedUtc.Ticks}:{length}");

    private FileStream Open(string key)
    {
        if (!IsValidKey(key) || SensitiveFiles.IsSensitive(key))
        {
            throw Failure(EngineMessageCodes.SourceKeyInvalid);
        }
        var path = Path.Combine(_source.RootPath, key);
        try
        {
            var expected = ExpectedLocation(key);
            var handle = RegularFile.Open(path, out var reason)
                ?? throw new SourceReadException(new EngineMessage(EngineMessageCodes.SourceDocumentUnreadable), reason);
            try
            {
                // Where the system cannot name an open file, the way to it is checked a second time.
                if (!RealPath.AreSame(RealPath.Of(handle) ?? ExpectedLocation(key), expected))
                {
                    throw Failure(EngineMessageCodes.SourceDocumentMoved);
                }
                if (RandomAccess.GetLength(handle) > _policy.MaxFileSizeBytes)
                {
                    throw new SourceReadException(
                        EngineMessage.Create(EngineMessageCodes.DocumentTooLarge, ("LimitBytes", _policy.MaxFileSizeBytes)));
                }
                return new FileStream(handle, FileAccess.Read, bufferSize: 1 << 16, handle.IsAsync);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is not SourceReadException && RealPath.IsPathFailure(ex))
        {
            throw new SourceReadException(new EngineMessage(EngineMessageCodes.SourceDocumentUnreadable), ex);
        }
    }

    /// <summary>
    /// The real path a key leads to when only links the policy follows are used. Every step is checked, so a link that appeared after the
    /// scan is noticed.
    /// </summary>
    private string ExpectedLocation(string key)
    {
        var root = RealPath.Of(_source.RootPath) ?? throw Failure(EngineMessageCodes.SourceUnavailable);
        var path = _source.RootPath;
        var real = root;
        var attributes = FileAttributes.None;
        foreach (var segment in key.Split('/'))
        {
            path = Path.Combine(path, segment);
            attributes = File.GetAttributes(path);
            var kind = RealPath.KindOf(path, attributes);
            if (kind is LinkKind.None or LinkKind.Cloud)
            {
                real = Path.Combine(real, segment);
                continue;
            }
            real = FollowedTarget(path, kind, root) ?? throw Failure(EngineMessageCodes.SourceDocumentMoved);
            attributes = File.GetAttributes(real);
            if (SensitiveFiles.IsSensitive(real) || SensitiveFiles.IsSensitiveFolder(real))
            {
                throw Failure(EngineMessageCodes.SourceDocumentMoved);
            }
        }
        if (_policy.CloudPlaceholders == CloudPlaceholderMode.Skip && RealPath.IsPlaceholder(attributes))
        {
            throw Failure(EngineMessageCodes.SourceDocumentNotDownloaded);
        }
        return real;
    }

    /// <summary>The real path behind a link, or null when the policy does not follow it or it is broken.</summary>
    private string? FollowedTarget(string path, LinkKind kind, string realRoot)
    {
        var mode = kind switch
        {
            LinkKind.Symbolic => _policy.SymbolicLinks,
            LinkKind.Junction => _policy.Junctions,
            _ => LinkMode.Skip,
        };
        if (mode == LinkMode.Skip || RealPath.Of(path) is not { } target)
        {
            return null;
        }
        return mode == LinkMode.Follow || RealPath.IsSameOrInside(target, realRoot) ? target : null;
    }

    private bool IsSelected(string key) =>
        !SensitiveFiles.IsSensitive(key)
        && (_extensions.Count == 0
            || _extensions.Contains(Path.GetExtension(key))
            || (_policy.WellKnownFiles && (SourceLanguages.IsWellKnownFile(key) || SourceLanguages.IsScriptWithoutExtension(key))));

    private static bool IsValidKey(string key)
    {
        if (!DocumentKey.IsValid(key))
        {
            return false;
        }
        foreach (var segment in key.Split('/'))
        {
            // On Windows ':' would name an alternate data stream or a drive, and '\' another folder.
            if (segment is "" or "." or ".." || (OperatingSystem.IsWindows() && segment.AsSpan().ContainsAny(':', '\\')))
            {
                return false;
            }
        }
        return true;
    }

    private static SourceReadException Failure(string code) => new(new EngineMessage(code));

    private sealed record Folder(string Path, string Key, string RealPath, Folder? Parent)
    {
        public string KeyOf(string name) => Key.Length == 0 ? name : Key + "/" + name;
    }

    /// <summary>One scan: the state of the walk and its results.</summary>
    private sealed class Scan(FileSystemConnector connector, CancellationToken cancellationToken)
    {
        /// <summary>More ways than this to one folder through links are not followed: links can multiply the paths without end.</summary>
        private const int MaxWaysToFolder = 16;

        /// <summary>Size of one <c>.gitignore</c>, and the patterns of all of them together.</summary>
        private const int MaxIgnoreFileBytes = 512 * 1024;
        private const int MaxIgnorePatterns = 50_000;

        private static readonly EnumerationOptions Everything = new()
        {
            IgnoreInaccessible = false, AttributesToSkip = FileAttributes.None, RecurseSubdirectories = false,
        };

        private readonly ScanPolicy _policy = connector._policy;
        private readonly IgnoreMatcher _ignored = new(OperatingSystem.IsWindows());
        private readonly IgnoreMatcher _gitIgnored = new(OperatingSystem.IsWindows());
        private readonly List<SourceEntry> _entries = [];
        private readonly List<SkippedSourceEntry> _skipped = [];
        private readonly List<SourceProblem> _problems = [];
        private readonly List<SourceProblem> _notices = [];
        private readonly Stack<Folder> _pending = new();
        private readonly Dictionary<string, int> _ways = new(
            OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        private string _realRoot = "";
        private bool _cloudBacked;

        public SourceScan Run()
        {
            _ignored.AddFolderNames(_policy.IgnoredFolderNames);
            ReportInvalid(null, _ignored.Add(_policy.IgnoreGlobs));
            var root = connector._source.RootPath;
            if (Directory.Exists(root) && RealPath.Of(root) is { } realRoot)
            {
                _realRoot = realRoot;
                _cloudBacked = RealPath.KindOf(root, File.GetAttributes(root)) == LinkKind.Cloud;
                _pending.Push(new Folder(root, "", realRoot, null));
            }
            else
            {
                _problems.Add(new SourceProblem(null, new EngineMessage(EngineMessageCodes.SourceUnavailable)));
            }
            while (_pending.TryPop(out var folder))
            {
                cancellationToken.ThrowIfCancellationRequested();
                Visit(folder);
            }
            // The order of a directory listing depends on the file system; the order of a scan does not.
            _entries.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            _skipped.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            return new SourceScan(_entries)
            {
                Skipped = _skipped, Problems = _problems, Notices = _notices, IsCloudBacked = _cloudBacked,
            };
        }

        private void Visit(Folder folder)
        {
            FileSystemInfo[] children;
            try
            {
                children = new DirectoryInfo(folder.Path).GetFileSystemInfos("*", Everything);
            }
            catch (Exception ex) when (RealPath.IsPathFailure(ex))
            {
                var code = folder.Parent is null ? EngineMessageCodes.SourceUnavailable : EngineMessageCodes.SourceFolderUnreadable;
                _problems.Add(new SourceProblem(folder.Parent is null ? null : folder.Key, new EngineMessage(code)));
                return;
            }
            if (_policy.RespectGitIgnore)
            {
                ReadGitIgnore(folder);
            }
            foreach (var child in children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = folder.KeyOf(child.Name);
                try
                {
                    if (child.Attributes.HasFlag(FileAttributes.Directory))
                    {
                        VisitFolder(folder, child, key);
                    }
                    else
                    {
                        VisitFile(child, key);
                    }
                }
                catch (Exception ex) when (RealPath.IsPathFailure(ex))
                {
                    _problems.Add(new SourceProblem(key, new EngineMessage(EngineMessageCodes.SourceDocumentUnreadable)));
                }
            }
        }

        private void VisitFolder(Folder parent, FileSystemInfo child, string key)
        {
            if (child.Name.Equals(".git", StringComparison.OrdinalIgnoreCase) || _ignored.IsIgnored(key, isFolder: true) || _gitIgnored.IsIgnored(key, isFolder: true))
            {
                return;
            }
            var kind = RealPath.KindOf(child.FullName, child.Attributes);
            _cloudBacked |= kind == LinkKind.Cloud;
            if (kind is LinkKind.None or LinkKind.Cloud)
            {
                _pending.Push(new Folder(child.FullName, key, Path.Combine(parent.RealPath, child.Name), parent));
                return;
            }
            var target = connector.FollowedTarget(child.FullName, kind, _realRoot);
            var ways = target is null ? 0 : _ways.GetValueOrDefault(target);
            if (target is null || SensitiveFiles.IsSensitiveFolder(target) || LeadsBack(parent, target) || ways == MaxWaysToFolder)
            {
                _skipped.Add(new SkippedSourceEntry(key, SourceSkipReason.Link));
                return;
            }
            _ways[target] = ways + 1;
            _pending.Push(new Folder(child.FullName, key, target, parent));
        }

        /// <summary>True when the target is a folder the walk came through, or one above it: following it would never end.</summary>
        private static bool LeadsBack(Folder? folder, string target)
        {
            for (; folder is not null; folder = folder.Parent)
            {
                if (RealPath.IsSameOrInside(folder.RealPath, target))
                {
                    return true;
                }
            }
            return false;
        }

        private void VisitFile(FileSystemInfo child, string key)
        {
            if (!connector.IsSelected(key) || _ignored.IsIgnored(key) || _gitIgnored.IsIgnored(key))
            {
                return;
            }
            // Read again: a directory listing on Windows may show an old size and time.
            var file = new FileInfo(child.FullName);
            var kind = RealPath.KindOf(file.FullName, child.Attributes);
            if (kind is not (LinkKind.None or LinkKind.Cloud))
            {
                var target = connector.FollowedTarget(file.FullName, kind, _realRoot);
                if (target is null || SensitiveFiles.IsSensitive(target))
                {
                    _skipped.Add(new SkippedSourceEntry(key, SourceSkipReason.Link));
                    return;
                }
                file = new FileInfo(target);
            }
            if (!RegularFile.IsRegular(file))
            {
                return;
            }
            var length = file.Length;
            var placeholder = RealPath.IsPlaceholder(file.Attributes);
            _cloudBacked |= placeholder || kind == LinkKind.Cloud;
            if (length > _policy.MaxFileSizeBytes)
            {
                _skipped.Add(new SkippedSourceEntry(key, SourceSkipReason.TooLarge, length));
                return;
            }
            if (placeholder && _policy.CloudPlaceholders == CloudPlaceholderMode.Skip)
            {
                _skipped.Add(new SkippedSourceEntry(key, SourceSkipReason.CloudPlaceholder, length));
                return;
            }
            var modified = file.LastWriteTimeUtc;
            _entries.Add(new SourceEntry(key, ChangeTokenOf(modified, length))
            {
                Kind = FileKinds.ForPath(key), SizeBytes = length, ModifiedAt = new DateTimeOffset(modified, TimeSpan.Zero),
            });
        }

        private void ReadGitIgnore(Folder folder)
        {
            var path = Path.Combine(folder.Path, ".gitignore");
            if (!File.Exists(path))
            {
                return;
            }
            var key = folder.KeyOf(".gitignore");
            try
            {
                if (ReadIgnoreFile(path, Path.Combine(folder.RealPath, ".gitignore")) is { } lines && _gitIgnored.Count + lines.Count <= MaxIgnorePatterns)
                {
                    ReportInvalid(key, _gitIgnored.Add(lines, folder.Key));
                    return;
                }
                _problems.Add(new SourceProblem(key, new EngineMessage(EngineMessageCodes.IgnoreFileUnreadable)));
            }
            catch (Exception ex) when (RealPath.IsPathFailure(ex))
            {
                _problems.Add(new SourceProblem(key, new EngineMessage(EngineMessageCodes.IgnoreFileUnreadable)));
            }
        }

        /// <summary>The lines of an ignore file, or null when it is a link (as in Git, whatever the policy says), no regular file or too large.</summary>
        private static List<string>? ReadIgnoreFile(string path, string expected)
        {
            // Not even opened: on Windows a link to a network share would sign in there.
            if (RealPath.KindOf(path, File.GetAttributes(path)) is not (LinkKind.None or LinkKind.Cloud))
            {
                return null;
            }
            using var handle = RegularFile.Open(path, out _);
            if (handle is null || !RealPath.AreSame(RealPath.Of(handle) ?? RealPath.Of(path) ?? "", expected) || RandomAccess.GetLength(handle) > MaxIgnoreFileBytes)
            {
                return null;
            }
            // Read through the limit, not through the length: the file may grow meanwhile.
            var bytes = new byte[MaxIgnoreFileBytes];
            var length = 0;
            int read;
            while (length < bytes.Length && (read = RandomAccess.Read(handle, bytes.AsSpan(length), length)) > 0)
            {
                length += read;
            }
            using var reader = new StreamReader(new MemoryStream(bytes, 0, length));
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                lines.Add(line);
            }
            return lines;
        }

        private void ReportInvalid(string? key, IReadOnlyList<int> lines)
        {
            foreach (var line in lines)
            {
                _notices.Add(new SourceProblem(key, EngineMessage.Create(EngineMessageCodes.IgnorePatternInvalid, ("Line", line))));
            }
        }
    }
}
