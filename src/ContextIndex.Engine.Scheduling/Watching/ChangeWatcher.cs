// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Files;

namespace ContextIndex.Engine.Scheduling.Watching;

/// <summary>A folder to watch and which changes in it matter.</summary>
/// <param name="Path">The full path of the folder.</param>
public sealed record WatchFolder(string Path)
{
    /// <summary>
    /// Changes inside folders with these names do not matter, at any depth. <c>.git</c> never matters. Compared without case on Windows
    /// and macOS.
    /// </summary>
    public IReadOnlyList<string> IgnoredFolderNames { get; init; } = [];

    /// <summary>
    /// Only files with these extensions matter, with or without the leading dot, compared without case; empty: all. Files without an
    /// extension, ignore files and folders always matter.
    /// </summary>
    public IReadOnlyList<string> Extensions { get; init; } = [];

    /// <summary>
    /// Only the files with these names directly in the folder matter, such as the one file of a source; empty: all. A name has no path.
    /// Subfolders, <see cref="Extensions"/> and <see cref="IgnoredFolderNames"/> then have no effect. Compared without case on Windows and
    /// macOS.
    /// </summary>
    public IReadOnlyList<string> FileNames { get; init; } = [];

    /// <summary>
    /// The folder of a source with the folder names and extensions of its <see cref="ScanPolicy"/>. Its ignore patterns are not applied:
    /// a change of an ignored file starts a run that finds nothing.
    /// </summary>
    public static WatchFolder Of(FileSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new WatchFolder(source.RootPath)
        {
            IgnoredFolderNames = source.Policy.IgnoredFolderNames,
            Extensions = source.Policy.Extensions,
        };
    }
}

/// <summary>What a watcher noticed.</summary>
public enum ChangeSignal
{
    /// <summary>Something changed.</summary>
    Changed,

    /// <summary>Changes were lost, for example because too many came at once. The watch goes on; the folder must be read again.</summary>
    ChangesLost,

    /// <summary>The watch ended, for example because the drive is gone. No further signal comes.</summary>
    Stopped,
}

/// <summary>A running watch. Disposing ends it; a late signal may still come.</summary>
public interface IChangeWatch : IDisposable
{
    /// <summary>False when the system does not report every change of this folder, as on network drives. It is then also rescanned.</summary>
    bool IsReliable { get; }
}

/// <summary>
/// Watches folders for changes. A signal says only that something changed, not what: a run compares the whole folder anyway, so moved
/// folders and thousands of renames cost no more than one changed file.
/// </summary>
public interface IChangeWatcher
{
    /// <summary>
    /// Starts to watch a folder with everything in it. Throws when that is not possible; the scheduler then rescans the folder and tries
    /// again later. <paramref name="onSignal"/> may be called on any thread, also before this method returns, and returns quickly.
    /// </summary>
    IChangeWatch Watch(WatchFolder folder, Action<ChangeSignal> onSignal);
}
