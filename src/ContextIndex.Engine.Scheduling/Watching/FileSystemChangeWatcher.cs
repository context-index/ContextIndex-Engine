// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Collections.Frozen;

namespace ContextIndex.Engine.Scheduling.Watching;

/// <summary>
/// Watches folders with <see cref="FileSystemWatcher"/>. Lost events are reported as <see cref="ChangeSignal.ChangesLost"/>, a watch that
/// broke as <see cref="ChangeSignal.Stopped"/>, and network drives are watched but reported as unreliable.
/// </summary>
public sealed class FileSystemChangeWatcher : IChangeWatcher
{
    /// <summary>The largest buffer that also works on network drives.</summary>
    private const int BufferSize = 64 * 1024;

    /// <inheritdoc/>
    public IChangeWatch Watch(WatchFolder folder, Action<ChangeSignal> onSignal)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(onSignal);
        return new FolderWatch(folder, onSignal);
    }

    /// <summary>Whether a folder lies on a network drive, where the server may not report changes of other computers.</summary>
    internal static bool IsNetworkPath(string path)
    {
        if (OperatingSystem.IsWindows() && path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            // \\?\C:\ and \\.\ are local device paths.
            return !(path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
                || path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase);
        }
        try
        {
            return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(path)! : path).DriveType == DriveType.Network;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed class FolderWatch : IChangeWatch
    {
        private readonly FileSystemWatcher _watcher;
        private readonly ChangeFilter _filter;
        private readonly Action<ChangeSignal> _onSignal;
        private int _ended;

        public FolderWatch(WatchFolder folder, Action<ChangeSignal> onSignal)
        {
            _filter = new ChangeFilter(folder);
            _onSignal = onSignal;
            IsReliable = !IsNetworkPath(folder.Path);
            _watcher = new FileSystemWatcher(folder.Path)
            {
                IncludeSubdirectories = folder.FileNames.Count == 0,
                InternalBufferSize = BufferSize,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            try
            {
                _watcher.Changed += (_, change) => OnContentChanged(change.FullPath);
                _watcher.Created += (_, change) => OnAppeared(change.FullPath);
                _watcher.Deleted += (_, change) => OnGone(change.FullPath);
                _watcher.Renamed += (_, change) =>
                {
                    OnGone(change.OldFullPath);
                    OnAppeared(change.FullPath);
                };
                _watcher.Error += (_, error) => OnError(error.GetException());
                _watcher.EnableRaisingEvents = true;
            }
            catch
            {
                _watcher.Dispose();
                throw;
            }
        }

        public bool IsReliable { get; }

        public void Dispose()
        {
            Interlocked.Exchange(ref _ended, 1);
            _watcher.Dispose();
        }

        // Writing a file also changes its folder. That event says nothing new, and for an ignored file it would start a run.
        private void OnContentChanged(string path)
        {
            if (_filter.FileMatters(path) && !Directory.Exists(path))
            {
                Signal(ChangeSignal.Changed);
            }
        }

        private void OnAppeared(string path)
        {
            var fileMatters = _filter.FileMatters(path);
            var folderMatters = _filter.FolderMatters(path);
            if (fileMatters == folderMatters ? fileMatters : Directory.Exists(path) ? folderMatters : fileMatters)
            {
                Signal(ChangeSignal.Changed);
            }
        }

        // What is gone may have been a folder, also with a name like "v1.2".
        private void OnGone(string path)
        {
            if (_filter.FileMatters(path) || _filter.FolderMatters(path))
            {
                Signal(ChangeSignal.Changed);
            }
        }

        private void OnError(Exception exception)
        {
            if (exception is InternalBufferOverflowException)
            {
                Signal(ChangeSignal.ChangesLost);
            }
            else if (Interlocked.Exchange(ref _ended, 1) == 0)
            {
                _onSignal(ChangeSignal.Stopped);
            }
        }

        private void Signal(ChangeSignal signal)
        {
            if (Volatile.Read(ref _ended) == 0)
            {
                _onSignal(signal);
            }
        }
    }
}

/// <summary>Whether a change of a path matters for a <see cref="WatchFolder"/>. Does not ask the file system.</summary>
internal sealed class ChangeFilter
{
    private static readonly StringComparison PathComparison = IsCaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string _root;
    private readonly FrozenSet<string> _ignoredFolders;
    private readonly FrozenSet<string> _extensions;
    private readonly FrozenSet<string> _fileNames;

    public ChangeFilter(WatchFolder folder)
    {
        if (!folder.FileNames.All(IsFileName))
        {
            throw new ArgumentException("A watched file is a name in the folder, without a path.", nameof(folder));
        }
        _fileNames = folder.FileNames.ToFrozenSet(IsCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        _root = Path.TrimEndingDirectorySeparator(folder.Path);
        _ignoredFolders = folder.IgnoredFolderNames.Append(".git")
            .ToFrozenSet(IsCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        _extensions = folder.Extensions.Select(extension => extension.Trim()).Where(extension => extension.Length > 0)
            .Select(extension => extension.StartsWith('.') ? extension : "." + extension)
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsCaseInsensitive => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    public static bool IsFileName(string name) =>
        !string.IsNullOrEmpty(name) && name is not ("." or "..") && string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal);

    /// <summary>Whether the change matters when the path is a file.</summary>
    public bool FileMatters(string path)
    {
        var names = NamesOf(path);
        if (names.Length == 0)
        {
            return true;
        }
        if (_fileNames.Count > 0)
        {
            return names.Length == 1 && _fileNames.Contains(names[0]);
        }
        if (names[..^1].Any(_ignoredFolders.Contains))
        {
            return false;
        }
        var extension = Path.GetExtension(names[^1]);
        // ".gitignore" has only an extension: it decides which files are listed.
        return _extensions.Count == 0 || extension.Length == 0 || extension.Length == names[^1].Length || _extensions.Contains(extension);
    }

    /// <summary>Whether the change matters when the path is a folder.</summary>
    public bool FolderMatters(string path) => _fileNames.Count == 0 && !NamesOf(path).Any(_ignoredFolders.Contains);

    /// <summary>
    /// The names below the root. None for a path outside the root as it is written (a short 8.3 name, a resolved link): it cannot be
    /// judged, so it matters.
    /// </summary>
    private string[] NamesOf(string path) => path.StartsWith(_root, PathComparison)
        ? path[_root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
        : [];
}
