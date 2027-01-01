// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Microsoft.Win32.SafeHandles;

namespace ContextIndex.Engine.Models.Tests;

/// <summary>Installing from a folder: states, repair, interruption, locks, licence, disk and events.</summary>
public sealed class ModelInstallerTests : ModelFixture
{
    private ValueTask<ModelInstallResult> InstallAsync(ModelInstaller installer, CancellationToken? cancellationToken = null) =>
        installer.InstallFromDirectoryAsync(SourceFolder, Model, cancellationToken: cancellationToken ?? Ct);

    [Fact]
    public async Task A_model_from_a_folder_is_installed_and_usable()
    {
        var installer = await OpenAsync();
        Assert.False(Directory.Exists(ModelsFolder));
        Assert.Equal(ModelState.Missing, (await installer.GetSearchModelStatusAsync(cancellationToken: Ct)).State);

        var result = await InstallAsync(installer);

        Assert.False(result.AlreadyInstalled);
        Assert.Equal(Installed, result.Folder);
        AssertInstalled();
        Assert.Equal(
            new ModelStatus(Id, ModelState.Usable) { EngineFormat = ModelFormats.OnnxEmbedding, Folder = Installed },
            await installer.GetSearchModelStatusAsync(verifyContent: true, Ct));
        Assert.True((await InstallAsync(installer)).AlreadyInstalled);
        var finished = Assert.Single(Events.OfType<ModelInstallFinished>());
        Assert.Equal((Id, ModelInstallOutcome.Installed, Model.TotalBytes), (finished.ModelId, finished.Outcome, finished.TransferredBytes));
    }

    [Fact]
    public async Task A_folder_with_a_file_that_is_held_for_a_moment_is_still_deleted()
    {
        var folder = Path.Combine(ModelsFolder, "held");
        Directory.CreateDirectory(folder);
        var file = new FileStream(Path.Combine(folder, "file"), FileMode.Create, FileAccess.Write, FileShare.None);

        // Returns at its first wait on Windows, where an open file cannot be deleted.
        var deleting = ModelDisk.TryDeleteFolderAsync(folder).AsTask();
        await file.DisposeAsync();
        await deleting;

        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task A_model_outside_the_catalog_needs_its_manifest_and_can_then_be_queried()
    {
        var installer = await OpenAsync(Options() with { Catalog = new ModelCatalog([]) });
        await FailsAsync(EngineMessageCodes.ModelUnknown, () => installer.InstallAsync(Id, IModelSource.FromDirectory(SourceFolder), cancellationToken: Ct));
        await InstallAsync(installer);
        Assert.Equal(ModelState.Usable, (await installer.GetStatusAsync(Id, true, Ct)).State);
        Assert.Equal(ModelState.Missing, (await installer.GetStatusAsync("../" + Id, true, Ct)).State);
    }

    [Fact]
    public async Task A_manifest_cannot_replace_the_files_the_catalog_pins()
    {
        var installer = await OpenAsync();
        var other = Model with { Files = [FileOf("model.onnx", [1, 2, 3])] };
        await FailsAsync(EngineMessageCodes.ModelManifestInvalid, () => installer.InstallFromDirectoryAsync(SourceFolder, other, cancellationToken: Ct));
    }

    [Fact]
    public async Task A_wrong_checksum_installs_nothing()
    {
        Weights[100] ^= 1;
        File.WriteAllBytes(Path.Combine(SourceFolder, "model.onnx"), Weights);
        var exception = await FailsAsync(EngineMessageCodes.ModelFileCorrupt, async () => await InstallAsync(await OpenAsync()));
        Assert.DoesNotContain(Root, exception.Message, StringComparison.Ordinal);
        Assert.Equal(ModelState.Missing, await StateAsync());
        AssertNoLeftovers();
        Assert.Equal(EngineMessageCodes.ModelFileCorrupt, Assert.Single(Events.OfType<ModelInstallFinished>()).ErrorCode);
    }

    [Theory]
    [InlineData(-1, EngineMessageCodes.ModelTransferInterrupted)]
    [InlineData(1, EngineMessageCodes.ModelFileCorrupt)]
    public async Task A_file_of_another_length_installs_nothing(int difference, string code)
    {
        var content = new byte[Weights.Length + difference];
        Array.Copy(Weights, content, Math.Min(Weights.Length, content.Length));
        File.WriteAllBytes(Path.Combine(SourceFolder, "model.onnx"), content);
        await FailsAsync(code, async () => await InstallAsync(await OpenAsync()));
        Assert.Equal(ModelState.Missing, await StateAsync());
        AssertNoLeftovers();
    }

    [Fact]
    public async Task A_folder_without_a_file_installs_nothing()
    {
        File.Delete(Path.Combine(SourceFolder, "data", "tokenizer.json"));
        await FailsAsync(EngineMessageCodes.ModelFileMissing, async () => await InstallAsync(await OpenAsync()));
        Assert.Equal(ModelState.Missing, await StateAsync());
        AssertNoLeftovers();
    }

    [Fact]
    public async Task A_process_that_dies_before_the_rename_leaves_only_staging_which_the_next_start_removes()
    {
        var afterCrash = Path.Combine(Root, "crash");
        // What is on the disk at this moment is what a killed process leaves.
        var disk = new TestDisk { BeforeMove = (_, _) => CopyFolder(ModelsFolder, afterCrash) };
        await InstallAsync(await OpenAsync(disk: disk));
        Assert.True(File.Exists(Path.Combine(afterCrash, ".engine-staging", Id, "model.json")));
        Assert.False(Directory.Exists(Path.Combine(afterCrash, Id)));

        var installer = await OpenAsync(Options() with { ModelsFolder = afterCrash });

        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(afterCrash, ".engine-staging")));
        Assert.Equal(ModelState.Missing, (await installer.GetStatusAsync(Id, true, Ct)).State);
        await InstallAsync(installer);
        Assert.Equal(ModelState.Usable, (await installer.GetStatusAsync(Id, true, Ct)).State);
    }

    [Fact]
    public async Task A_process_that_dies_between_the_two_renames_of_a_replacement_keeps_the_previous_version()
    {
        await InstallAsync(await OpenAsync());
        var newer = Model with { Files = [FileOf("data/tokenizer.json", Tokenizer)] };
        var afterCrash = Path.Combine(Root, "crash");
        var disk = new TestDisk
        {
            BeforeMove = (from, _) =>
            {
                if (from.Contains(".engine-staging", StringComparison.Ordinal))
                {
                    CopyFolder(ModelsFolder, afterCrash);
                }
            },
        };
        var options = Options() with { Catalog = new ModelCatalog([newer]) };
        var updating = await OpenAsync(options, disk);
        Assert.Equal(ModelState.Missing, (await updating.GetStatusAsync(Id, true, Ct)).State);
        await updating.InstallFromDirectoryAsync(SourceFolder, newer, cancellationToken: Ct);
        Assert.Equal(ModelState.Usable, (await updating.GetStatusAsync(Id, true, Ct)).State);
        Assert.False(File.Exists(Path.Combine(Installed, "model.onnx")));
        Assert.False(Directory.Exists(Path.Combine(afterCrash, Id)));

        var installer = await OpenAsync(Options() with { ModelsFolder = afterCrash });
        Assert.Equal(ModelState.Usable, (await installer.GetStatusAsync(Id, true, Ct)).State);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(afterCrash, ".replaced")));
    }

    [Fact]
    public async Task A_full_disk_during_the_second_rename_of_a_replacement_keeps_the_previous_version()
    {
        await InstallAsync(await OpenAsync());
        var newer = Model with { Files = [FileOf("data/tokenizer.json", Tokenizer)] };
        var disk = new TestDisk
        {
            BeforeMove = (from, _) =>
            {
                if (from.Contains(".engine-staging", StringComparison.Ordinal))
                {
                    throw new IOException("full", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);
                }
            },
        };
        var options = Options() with { Catalog = new ModelCatalog([newer]) };
        var installer = await OpenAsync(options, disk);

        await FailsAsync(EngineMessageCodes.ModelDiskFull, () => installer.InstallFromDirectoryAsync(SourceFolder, newer, cancellationToken: Ct));

        Assert.Equal(Weights, File.ReadAllBytes(Path.Combine(Installed, "model.onnx")));
        Assert.Equal(ModelState.Usable, await StateAsync());
        AssertNoLeftovers();
    }

    [Fact]
    public async Task A_failed_activation_brings_the_previous_version_back()
    {
        await InstallAsync(await OpenAsync());
        File.WriteAllText(Path.Combine(Installed, "data", "tokenizer.json"), "damaged");
        var disk = new TestDisk
        {
            BeforeMove = (from, _) =>
            {
                if (from.Contains(".engine-staging", StringComparison.Ordinal))
                {
                    throw new UnauthorizedAccessException("in use");
                }
            },
        };
        var installer = await OpenAsync(disk: disk);
        await FailsAsync(EngineMessageCodes.ModelFolderAccessFailed, () => InstallAsync(installer));
        Assert.Equal(Weights, File.ReadAllBytes(Path.Combine(Installed, "model.onnx")));
        Assert.Equal(ModelState.Corrupt, await StateAsync());
        AssertNoLeftovers();
    }

    [Fact]
    public async Task A_damaged_file_makes_the_model_corrupt_and_installing_transfers_only_this_file()
    {
        var installer = await OpenAsync();
        await InstallAsync(installer);
        var path = Path.Combine(Installed, "data", "tokenizer.json");
        File.WriteAllBytes(path, new byte[Tokenizer.Length]);
        Assert.Equal(ModelState.Usable, await StateAsync(verifyContent: false));
        Assert.Equal(ModelState.Corrupt, await StateAsync());
        File.Delete(path);
        Assert.Equal(ModelState.Corrupt, await StateAsync(verifyContent: false));

        // The source has only the damaged file, so the repair cannot read the other one again.
        File.Delete(Path.Combine(SourceFolder, "model.onnx"));
        await InstallAsync(installer);

        AssertInstalled();
        Assert.Equal(ModelState.Usable, await StateAsync());
        Assert.Equal(Tokenizer.Length, Events.OfType<ModelInstallFinished>()[^1].TransferredBytes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{\"model\":null,\"licenceAccepted\":false}")]
    public async Task A_missing_or_damaged_record_is_repaired_without_a_transfer(string? record)
    {
        var installer = await OpenAsync();
        await InstallAsync(installer);
        var path = Path.Combine(Installed, "model.json");
        File.Delete(path);
        if (record is not null)
        {
            File.WriteAllText(path, record);
        }
        Assert.Equal(ModelState.Corrupt, await StateAsync());
        Directory.Delete(SourceFolder, recursive: true);
        await InstallAsync(installer);
        AssertInstalled();
        Assert.Equal(ModelState.Usable, await StateAsync());
    }

    [Fact]
    public async Task A_cancelled_installation_leaves_nothing()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var installer = await OpenAsync();
        var progress = new Progress(value =>
        {
            if (value.Step == ModelInstallStep.Transferring && value.DoneBytes > 0)
            {
                cancel.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await installer.InstallFromDirectoryAsync(SourceFolder, Model, progress, cancel.Token));
        Assert.Equal(ModelState.Missing, await StateAsync());
        AssertNoLeftovers();
        Assert.Equal(ModelInstallOutcome.Cancelled, Assert.Single(Events.OfType<ModelInstallFinished>()).Outcome);
    }

    [Fact]
    public async Task Two_installations_of_a_model_run_one_after_the_other_and_transfer_once()
    {
        var source = new GatedSource(IModelSource.FromDirectory(SourceFolder));
        // Two installers share the folder like two processes do: only the lock file connects them.
        var first = (await OpenAsync()).InstallAsync(Id, source, cancellationToken: Ct).AsTask();
        await source.Entered.Task.WaitAsync(Ct);
        var second = (await OpenAsync()).InstallAsync(Id, source, cancellationToken: Ct).AsTask();
        using (var impatient = new CancellationTokenSource(TimeSpan.FromMilliseconds(300)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                async () => await (await OpenAsync()).InstallAsync(Id, source, cancellationToken: impatient.Token));
        }
        Assert.False(second.IsCompleted);
        Assert.True(Directory.Exists(Path.Combine(ModelsFolder, ".engine-staging", Id)));

        source.Continue.SetResult();

        Assert.False((await first).AlreadyInstalled);
        Assert.True((await second).AlreadyInstalled);
        Assert.Equal(Model.Files.Count, source.Opened);
        AssertInstalled();
    }

    [Fact]
    public async Task A_full_disk_is_found_before_the_transfer()
    {
        var installer = await OpenAsync(Options() with { FreeSpaceReserveBytes = 10 }, new TestDisk { FreeBytes = Model.TotalBytes + 9 });
        var exception = await FailsAsync(EngineMessageCodes.ModelDiskFull, () => InstallAsync(installer));
        Assert.Equal((Model.TotalBytes + 10).ToString(System.Globalization.CultureInfo.InvariantCulture), exception.EngineMessage.Args["RequiredBytes"]);
        Assert.Equal(0, Assert.Single(Events.OfType<ModelInstallFinished>()).TransferredBytes);
        AssertNoLeftovers();
        await InstallAsync(await OpenAsync(Options() with { FreeSpaceReserveBytes = 10 }, new TestDisk { FreeBytes = Model.TotalBytes + 10 }));
    }

    [Fact]
    public async Task A_disk_that_fills_up_during_the_transfer_installs_nothing()
    {
        var installer = await OpenAsync(disk: new TestDisk { FreeBytes = null, FailWritesAfter = 200_000 });
        await FailsAsync(EngineMessageCodes.ModelDiskFull, () => InstallAsync(installer));
        Assert.Equal(ModelState.Missing, await StateAsync());
        AssertNoLeftovers();
    }

    [Fact]
    public async Task A_licence_is_accepted_before_the_transfer_and_asked_only_once()
    {
        Model = Model with { Licence = new ModelLicence("Special terms") { RequiresAcceptance = true, Url = "https://example.org/terms" } };
        await FailsAsync(EngineMessageCodes.ModelLicenceNotAccepted, async () => await InstallAsync(await OpenAsync()));
        var asked = 0;
        var answer = false;
        var options = Options() with
        {
            AcceptLicenceAsync = (model, _) =>
            {
                Assert.Equal("Special terms", model.Licence.Name);
                asked++;
                return ValueTask.FromResult(answer);
            },
        };
        var installer = await OpenAsync(options);
        await FailsAsync(EngineMessageCodes.ModelLicenceNotAccepted, () => InstallAsync(installer));
        Assert.All(Events.OfType<ModelInstallFinished>(), finished => Assert.Equal(0, finished.TransferredBytes));
        Assert.Equal(ModelState.Missing, await StateAsync());

        answer = true;
        await InstallAsync(installer);
        File.Delete(Path.Combine(Installed, "data", "tokenizer.json"));
        await InstallAsync(installer);
        Assert.Equal(2, asked);
        Assert.Equal(ModelState.Usable, await StateAsync());
    }

    [Fact]
    public async Task An_installed_model_whose_licence_changed_needs_acceptance_but_no_transfer()
    {
        await InstallAsync(await OpenAsync());
        Model = Model with { Licence = new ModelLicence("New terms") { RequiresAcceptance = true } };
        Assert.Equal(ModelState.NeedsLicenceAcceptance, await StateAsync());
        Directory.Delete(SourceFolder, recursive: true);
        await InstallAsync(await OpenAsync(Options() with { AcceptLicenceAsync = (_, _) => ValueTask.FromResult(true) }));
        Assert.Equal(ModelState.Usable, await StateAsync());
    }

    [Fact]
    public async Task A_model_of_another_engine_format_is_incompatible_and_not_installed()
    {
        Model = Model with { EngineFormat = "future-2" };
        var installer = await OpenAsync();
        var status = await installer.GetSearchModelStatusAsync(cancellationToken: Ct);
        Assert.Equal((ModelState.Incompatible, "future-2"), (status.State, status.EngineFormat));
        await FailsAsync(EngineMessageCodes.ModelFormatUnsupported, () => InstallAsync(installer));
        Assert.False(Directory.Exists(ModelsFolder));
    }

    [Fact]
    public async Task Progress_rises_to_the_size_of_the_model_and_ends_finished()
    {
        var reports = new List<ModelInstallProgress>();
        await (await OpenAsync()).InstallFromDirectoryAsync(SourceFolder, Model, new Progress(reports.Add), Ct);
        Assert.All(reports, report => Assert.Equal((Id, Model.TotalBytes), (report.ModelId, report.TotalBytes)));
        Assert.Equal(reports.Select(report => report.DoneBytes).Order(), reports.Select(report => report.DoneBytes));
        Assert.Contains(reports, report => report.Step == ModelInstallStep.Transferring && report.DoneBytes == Model.TotalBytes);
        Assert.Equal(ModelInstallStep.Finished, reports[^1].Step);
        Assert.Single(reports, report => report.Step == ModelInstallStep.Finished);
    }

    [Fact]
    public async Task A_link_in_place_of_a_work_folder_is_refused()
    {
        var outside = Directory.CreateDirectory(Path.Combine(Root, "outside")).FullName;
        Directory.CreateDirectory(ModelsFolder);
        var link = Path.Combine(ModelsFolder, ".engine-staging");
        if (OperatingSystem.IsWindows())
        {
            // A junction needs no privilege, unlike a symbolic link.
            using var process = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/d", "/c", "mklink", "/J", link, outside]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
            await process.WaitForExitAsync(Ct);
            Assert.Equal(0, process.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, outside);
        }
        var failure = await Assert.ThrowsAsync<ModelException>(async () => await OpenAsync());
        Assert.Equal(EngineMessageCodes.ModelFolderAccessFailed, failure.ErrorCode);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    private sealed class GatedSource(IModelSource inner) : IModelSource
    {
        private int _opened;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Opened => _opened;

        public bool SupportsResume => inner.SupportsResume;

        public async ValueTask<ModelContent> OpenAsync(ModelManifest model, ModelFile file, long offset, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _opened);
            Entered.TrySetResult();
            await Continue.Task.WaitAsync(cancellationToken);
            return await inner.OpenAsync(model, file, offset, cancellationToken);
        }
    }
}

/// <summary>A disk with a given size, or one that fails or reports before a rename.</summary>
internal sealed class TestDisk : ModelDisk
{
    public long? FreeBytes { get; init; } = long.MaxValue;

    public int FailWritesAfter { get; init; } = int.MaxValue;

    public Action<string, string>? BeforeMove { get; init; }

    /// <summary>The number of the last change of every file in the change journal; null: there is none.</summary>
    public long? Usn { get; set; }

    public override long? GetUsn(SafeFileHandle file) => Usn;

    public override long? GetFreeBytes(string folder) => FreeBytes;

    public override Stream Append(string path) => FailWritesAfter == int.MaxValue ? base.Append(path) : new FullStream(base.Append(path), FailWritesAfter);

    public override ValueTask MoveFolderAsync(string from, string to)
    {
        BeforeMove?.Invoke(from, to);
        return base.MoveFolderAsync(from, to);
    }

    private sealed class FullStream(Stream inner, int limit) : Stream
    {
        private int _written;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => inner.Length;

        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _written += buffer.Length;
            return _written > limit
                ? throw new IOException("full", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28)
                : inner.WriteAsync(buffer, cancellationToken);
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void SetLength(long value) => inner.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
