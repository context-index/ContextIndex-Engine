// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.AccessControl;
using System.Security.Principal;

namespace ContextIndex.Engine.Models.Tests;

/// <summary>Folders the operating system really refuses to read or to write.</summary>
public sealed class FolderAccessTests : ModelFixture
{
    [Fact]
    public async Task An_unreadable_folder_is_left_out_of_the_unrecorded_models()
    {
        foreach (var name in new[] { "first", "locked", "second" })
        {
            CopyFolder(SourceFolder, Path.Combine(ModelsFolder, name));
        }
        var installer = await OpenAsync();
        var locked = Path.Combine(ModelsFolder, "locked");

        using (Deny(locked, read: true))
        {
            Assert.SkipUnless(Refused(() => Directory.GetFiles(locked)), "This account can read every folder.");

            var found = await installer.ListUnrecordedModelsAsync(Ct);

            Assert.Equal(["first", "second"], found.Select(folder => folder.Name));
        }
        Assert.Equal(3, (await installer.ListUnrecordedModelsAsync(Ct)).Count);
    }

    [Fact]
    public async Task A_folder_whose_record_is_in_use_is_left_out_of_the_unrecorded_models()
    {
        CopyFolder(SourceFolder, Path.Combine(ModelsFolder, "first"));
        CopyFolder(SourceFolder, Installed);
        var installer = await OpenAsync();
        using var held = new FileStream(Path.Combine(Installed, "model.json"), FileMode.Create, FileAccess.Write, FileShare.None);

        var found = await installer.ListUnrecordedModelsAsync(Ct);

        Assert.Equal(["first"], found.Select(folder => folder.Name));
    }

    [Fact]
    public async Task An_unreadable_model_folder_is_left_out_of_the_models()
    {
        CopyFolder(SourceFolder, Installed);
        var own = Path.Combine(Root, "own");
        var installer = await OpenAsync(Options() with { ReferencesFolder = own });
        await installer.AdoptInPlaceAsync(Model, Installed, cancellationToken: Ct);
        // The record in the folder of the model, as an installation writes it.
        File.Move(Path.Combine(own, Id + ".json"), Path.Combine(Installed, "model.json"), overwrite: true);
        Assert.False(Assert.Single(await installer.ListModelsAsync(Ct)).IsReference);

        using (Deny(Installed, read: true))
        {
            Assert.SkipUnless(Refused(() => Directory.GetFiles(Installed)), "This account can read every folder.");

            Assert.Empty(await installer.ListModelsAsync(Ct));
        }
        Assert.Single(await installer.ListModelsAsync(Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_model_whose_record_is_in_use_is_left_out_of_the_models(bool isReference)
    {
        CopyFolder(SourceFolder, Installed);
        var own = Path.Combine(Root, "own");
        var installer = await OpenAsync(Options() with { ReferencesFolder = own });
        await installer.AdoptInPlaceAsync(Model, Installed, cancellationToken: Ct);
        // A second model that stays readable.
        var other = Model with { Id = "other-model" };
        var folder = Path.Combine(ModelsFolder, other.Id);
        CopyFolder(SourceFolder, folder);
        await installer.AdoptInPlaceAsync(other, folder, cancellationToken: Ct);
        if (!isReference)
        {
            // The record in the folder of the model, as an installation writes it.
            File.Move(Path.Combine(own, Id + ".json"), Path.Combine(Installed, "model.json"), overwrite: true);
        }
        var record = isReference ? Path.Combine(own, Id + ".json") : Path.Combine(Installed, "model.json");
        using (new FileStream(record, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var found = await installer.ListModelsAsync(Ct);

            Assert.Equal([other.Id], found.Select(entry => entry.Model.Id));
        }
        Assert.Equal(2, (await installer.ListModelsAsync(Ct)).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_model_is_adopted_from_a_models_folder_without_write_access(bool hasWorkFolders)
    {
        CopyFolder(SourceFolder, Installed);
        if (hasWorkFolders)
        {
            // What another installation that can write left there, also an interrupted installation.
            Directory.CreateDirectory(Path.Combine(ModelsFolder, ".locks", "use"));
            Directory.CreateDirectory(Path.Combine(ModelsFolder, ".engine-staging", "other-model"));
        }
        var own = Path.Combine(Root, "own");
        var before = Snapshot(ModelsFolder);

        using (Deny(ModelsFolder, read: false))
        {
            Assert.SkipUnless(Refused(() => File.WriteAllText(Path.Combine(Installed, "probe"), "")), "This account can write every folder.");
            var installer = await OpenAsync(Options() with { ReferencesFolder = own, VerifyContentOnOpen = false });

            Assert.Equal(Installed, (await installer.AdoptInPlaceAsync(Model, Installed, cancellationToken: Ct)).Folder);

            Assert.Equal(Installed, (await installer.GetStatusAsync(Id, verifyContent: true, Ct)).Folder);
            using (var lease = await installer.OpenModelAsync(Id, Ct))
            {
                Assert.Equal(Installed, lease!.Folder);
            }
            Assert.True(Assert.Single(await installer.ListModelsAsync(Ct)).IsReference);
            Assert.True(await installer.RemoveAsync(Id, Ct));
            Assert.Empty(await installer.ListModelsAsync(Ct));
            Assert.Equal(before, Snapshot(ModelsFolder));
        }
    }

    [Fact]
    public async Task Adopting_writes_nothing_into_the_models_folder()
    {
        CopyFolder(SourceFolder, Installed);
        var before = Snapshot(ModelsFolder);
        var installer = await OpenAsync(Options() with { ReferencesFolder = Path.Combine(Root, "own") });

        await installer.AdoptInPlaceAsync(Model, Installed, cancellationToken: Ct);
        Assert.True(await installer.RemoveAsync(Id, Ct));

        Assert.Equal(before, Snapshot(ModelsFolder));
    }

    private static string[] Snapshot(string folder) =>
        [.. new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            // Of files the size and time too; NTFS lists the time of a folder late.
            .Select(entry => Path.GetRelativePath(folder, entry.FullName) + (entry is FileInfo file ? $" {file.Length} {file.LastWriteTimeUtc.Ticks}" : ""))
            .Order(StringComparer.Ordinal)];

    private static bool Refused(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Takes away the right to read, or to write, in a folder and everything below it until the result is disposed.</summary>
    private static Restore Deny(string folder, bool read)
    {
        var directory = new DirectoryInfo(folder);
        if (OperatingSystem.IsWindows())
        {
            var rule = new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User!,
                read ? FileSystemRights.ReadData : FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Deny);
            var access = directory.GetAccessControl();
            access.AddAccessRule(rule);
            directory.SetAccessControl(access);
            return new Restore(() =>
            {
                if (OperatingSystem.IsWindows())
                {
                    access.RemoveAccessRule(rule);
                    directory.SetAccessControl(access);
                }
            });
        }
        // The deepest first, so that each can still be reached.
        var modes = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
            .OrderByDescending(entry => entry.FullName.Length)
            .Append(directory)
            .Select(entry => (entry.FullName, Mode: OperatingSystem.IsWindows() ? default : File.GetUnixFileMode(entry.FullName)))
            .ToArray();
        foreach (var (path, mode) in modes)
        {
            File.SetUnixFileMode(path, read ? UnixFileMode.None : mode & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
        }
        return new Restore(() =>
        {
            foreach (var (path, mode) in modes.Reverse())
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(path, mode);
                }
            }
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
