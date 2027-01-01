// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Models.Tests;

/// <summary>Listing and removing models, partial downloads, and opening without reading verified files again.</summary>
public sealed class ModelLifecycleTests : ModelFixture
{
    private ValueTask<ModelInstallResult> InstallAsync(ModelInstaller installer, IModelSource? source = null) =>
        installer.InstallAsync(Id, source ?? IModelSource.FromDirectory(SourceFolder), cancellationToken: Ct);

    [Fact]
    public async Task An_installed_model_is_listed_and_removed()
    {
        var installer = await OpenAsync(Options() with { Application = "host" });
        Assert.Empty(await installer.ListModelsAsync(Ct));
        Assert.False(await installer.RemoveAsync(Id, Ct));
        Assert.False(await installer.RemoveAsync("../source", Ct));
        await InstallAsync(installer);
        var entry = Assert.Single(await installer.ListModelsAsync(Ct));
        Assert.Equal((Id, Installed, "host", false), (entry.Model.Id, entry.Folder, entry.InstalledBy, entry.Adopted));

        Assert.True(await installer.RemoveAsync(Id, Ct));
        Assert.False(Directory.Exists(Installed));
        Assert.Empty(await installer.ListModelsAsync(Ct));
        AssertNoLeftovers();
    }

    /// <summary>
    /// A record that cannot be read just now is named by the overload that reports it (Edu Index request B10), instead of silently being
    /// left out as the other overload does.
    /// </summary>
    [Fact]
    public async Task A_record_in_use_is_named_in_the_unreadable_ids()
    {
        var installer = await OpenAsync();
        await InstallAsync(installer);
        using (new FileStream(Path.Combine(Installed, "model.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var listing = await installer.ListModelsAsync(true, Ct);
            Assert.Empty(listing.Models);
            Assert.Equal([Id], listing.UnreadableIds);
        }
        var clean = await installer.ListModelsAsync(true, Ct);
        Assert.Single(clean.Models);
        Assert.Empty(clean.UnreadableIds);
    }

    [Fact]
    public async Task An_open_model_is_not_removed()
    {
        var installer = await OpenAsync(Options() with { InUseTimeout = TimeSpan.FromMilliseconds(300) });
        await InstallAsync(installer);
        using (await installer.OpenModelAsync(Id, Ct))
        {
            var exception = await Assert.ThrowsAsync<ModelException>(async () => await installer.RemoveAsync(Id, Ct));
            Assert.Equal(EngineMessageCodes.ModelInUse, exception.ErrorCode);
            AssertInstalled();
        }
        Assert.True(await installer.RemoveAsync(Id, Ct));
    }

    [Fact]
    public async Task A_model_copied_by_hand_is_listed_as_adopted_and_removed_only_with_a_yes()
    {
        CopyFolder(SourceFolder, Installed);
        var installer = await OpenAsync();
        await InstallAsync(installer);
        Assert.True(Assert.Single(await installer.ListModelsAsync(Ct)).Adopted);
        var exception = await Assert.ThrowsAsync<ModelException>(async () => await installer.RemoveAsync(Id, Ct));
        Assert.Equal(EngineMessageCodes.ModelFolderHasOtherFiles, exception.ErrorCode);
        AssertInstalled();

        ModelReplacement? asked = null;
        var confirming = await OpenAsync(Options() with
        {
            ConfirmReplaceAsync = (replacement, _) => ValueTask.FromResult((asked = replacement) is not null),
        });
        Assert.True(await confirming.RemoveAsync(Id, Ct));
        Assert.Equal(3, asked!.Files.Count);
        Assert.False(Directory.Exists(Installed));
    }

    [Fact]
    public async Task A_folder_that_is_no_model_is_never_removed()
    {
        var other = Path.Combine(ModelsFolder, "something");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "notes.txt"), "mine");
        var installer = await OpenAsync(Options() with { ConfirmReplaceAsync = (_, _) => ValueTask.FromResult(true) });
        await Assert.ThrowsAsync<ModelException>(async () => await installer.RemoveAsync("something", Ct));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(other, "notes.txt")));
    }

    [Fact]
    public async Task A_partial_download_is_listed_and_discarded()
    {
        var installer = await OpenAsync();
        Assert.Empty(await installer.ListPartialDownloadsAsync(Ct));
        await Assert.ThrowsAsync<ModelException>(async () => await InstallAsync(installer, new HalfSource(Weights)));
        var partial = Assert.Single(await installer.ListPartialDownloadsAsync(Ct));
        Assert.Equal((Id, 1000L, Model.TotalBytes, false), (partial.ModelId, partial.DownloadedBytes, partial.TotalBytes, partial.IsInstalling));

        Assert.True(await installer.DiscardPartialDownloadAsync(Id, Ct));
        Assert.False(await installer.DiscardPartialDownloadAsync(Id, Ct));
        Assert.False(await installer.DiscardPartialDownloadAsync("..", Ct));
        Assert.Empty(await installer.ListPartialDownloadsAsync(Ct));
        AssertNoLeftovers();
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public async Task A_verified_file_is_read_again_only_when_asked_or_written_since(bool verify, bool newer, bool opens)
    {
        var installer = await OpenAsync(Options() with { VerifyContentOnOpen = verify });
        await InstallAsync(installer);
        var file = Path.Combine(Installed, "model.onnx");
        var written = File.GetLastWriteTimeUtc(file);
        File.WriteAllBytes(file, new byte[Weights.Length]);
        File.SetLastWriteTimeUtc(file, newer ? DateTime.UtcNow.AddMinutes(5) : written);
        if (opens)
        {
            using var lease = await installer.OpenModelAsync(Id, Ct);
            Assert.NotNull(lease);
        }
        else
        {
            await Assert.ThrowsAsync<ModelException>(async () => await installer.OpenModelAsync(Id, Ct));
        }
    }

    /// <summary>Delivers 1000 bytes of the first file and then ends.</summary>
    private sealed class HalfSource(byte[] content) : IModelSource
    {
        public bool SupportsResume => true;

        public ValueTask<ModelContent> OpenAsync(ModelManifest model, ModelFile file, long offset, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ModelContent(new MemoryStream(content[..1000])));
    }
}
