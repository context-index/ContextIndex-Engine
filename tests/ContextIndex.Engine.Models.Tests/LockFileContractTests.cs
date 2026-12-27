// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;

namespace ContextIndex.Engine.Models.Tests;

/// <summary>
/// The documented lock file of a model in use (<see cref="ModelInstaller.OpenModelAsync"/>, <c>docs/PACKAGES.md</c>), taken part in as another
/// program would: with the path and the open modes of the documentation and nothing of the engine.
/// </summary>
public sealed class LockFileContractTests : ModelFixture
{
    private string LockFile => Path.Combine(ModelsFolder, ".locks", "use", Id + ".lock");

    private FileStream Use() => new(LockFile, FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read);

    private FileStream Alone() => new(LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private async Task<ModelInstaller> InstalledAsync()
    {
        var installer = await OpenAsync(Options() with { InUseTimeout = TimeSpan.FromMilliseconds(300) });
        await installer.InstallAsync(Id, IModelSource.FromDirectory(SourceFolder), cancellationToken: Ct);
        return installer;
    }

    [Fact]
    public async Task Another_program_sees_that_a_model_is_open()
    {
        var installer = await InstalledAsync();

        using (var lease = await installer.OpenModelAsync(Id, Ct))
        {
            Assert.True(File.Exists(LockFile));
            Assert.Throws<IOException>(() => Alone().Dispose());
            Use().Dispose(); // Other readers are welcome.
        }

        Alone().Dispose();
    }

    [Fact]
    public async Task A_model_another_program_uses_is_not_removed()
    {
        var installer = await InstalledAsync();

        using (Use())
        {
            var refused = await Assert.ThrowsAsync<ModelException>(async () => await installer.RemoveAsync(Id, Ct));
            Assert.Equal(EngineMessageCodes.ModelInUse, refused.ErrorCode);
            AssertInstalled();
        }

        Assert.True(await installer.RemoveAsync(Id, Ct));
    }

    [Fact]
    public async Task A_model_another_program_replaces_is_opened_after_it()
    {
        var installer = await InstalledAsync();
        Task<Embeddings.ModelFolderLease?> opening;

        using (Alone())
        {
            opening = installer.OpenModelAsync(Id, Ct).AsTask();
            await Task.Delay(300, Ct);
            Assert.False(opening.IsCompleted);
        }

        using var lease = await opening;
        Assert.Equal(Installed, lease!.Folder);
    }

    [Fact]
    public async Task An_adoption_creates_no_lock_folder_and_a_program_that_creates_it_gets_the_lock()
    {
        var installer = await OpenAsync(Options() with { ReferencesFolder = Path.Combine(Root, "references") });
        await installer.AdoptInPlaceAsync(Model, SourceFolder, cancellationToken: Ct);

        using (await installer.OpenModelAsync(Id, Ct))
        {
            Assert.False(Directory.Exists(Path.Combine(ModelsFolder, ".locks")));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(LockFile)!);
        using (await installer.OpenModelAsync(Id, Ct))
        {
            Assert.Throws<IOException>(() => Alone().Dispose());
        }
    }

    [Fact]
    public async Task On_Linux_the_lock_is_that_of_flock()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Uses the flock program of Linux.");
        var installer = await InstalledAsync();

        using (await installer.OpenModelAsync(Id, Ct))
        {
            Assert.Equal(1, await FlockAsync("-x"));
            Assert.Equal(0, await FlockAsync("-s"));
        }
        Assert.Equal(0, await FlockAsync("-x"));

        // And the other way round: a lock of flock keeps the installer out.
        using var holder = Process.Start(new ProcessStartInfo("flock", ["-s", LockFile, "sh", "-c", "echo held; read line"])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        })!;
        Assert.Equal("held", await holder.StandardOutput.ReadLineAsync(Ct));
        var refused = await Assert.ThrowsAsync<ModelException>(async () => await installer.RemoveAsync(Id, Ct));
        Assert.Equal(EngineMessageCodes.ModelInUse, refused.ErrorCode);
        holder.StandardInput.Close();
        await holder.WaitForExitAsync(Ct);
        Assert.True(await installer.RemoveAsync(Id, Ct));
    }

    /// <summary>The exit code of <c>flock</c> when it tries the lock once: 0 when it got it, 1 when it is held.</summary>
    private async Task<int> FlockAsync(string mode)
    {
        using var process = Process.Start(new ProcessStartInfo("flock", ["-n", mode, LockFile, "true"]))!;
        await process.WaitForExitAsync(Ct);
        return process.ExitCode;
    }
}
