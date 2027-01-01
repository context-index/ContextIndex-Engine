// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json.Nodes;

namespace ContextIndex.Engine.Models.Tests;

/// <summary>Models that were not put there by the installer, partial downloads and what is checked before a model is replaced.</summary>
public sealed class AdoptionAndPartialTests : ModelFixture
{
    private string Shared => Path.Combine(Root, "shared", Id);

    private ValueTask<ModelInstallResult> InstallAsync(ModelInstaller installer, IModelSource? source = null) =>
        installer.InstallAsync(Id, source ?? IModelSource.FromDirectory(SourceFolder), cancellationToken: Ct);

    [Fact]
    public async Task A_replaced_file_with_the_old_time_is_noticed_without_verification_and_an_unchanged_one_is_not_read()
    {
        var installer = await OpenAsync(Options() with { VerifyContentOnOpen = false });
        await InstallAsync(installer);
        var file = Path.Combine(Installed, "model.onnx");
        var written = File.GetLastWriteTimeUtc(file);

        File.Delete(file);
        File.WriteAllBytes(file, new byte[Weights.Length]);
        File.SetLastWriteTimeUtc(file, written);
        await Assert.ThrowsAsync<ModelException>(async () => await installer.OpenModelAsync(Id, Ct));

        // Recorded as verified with the identity it has now, the wrong content opens: the file is not read. Its number in the change
        // journal, taken for the file as it was before, no longer applies to the identity now recorded for it; without one, the
        // identity alone is trusted, as it would be from an earlier version that never recorded one.
        var path = Path.Combine(Installed, "model.json");
        var record = JsonNode.Parse(File.ReadAllText(path))!;
        record["verified"]!["model.onnx"] = FileIdentity.Of(file);
        (record["verifiedUsns"] as JsonObject)?.Remove("model.onnx");
        File.WriteAllText(path, record.ToJsonString());
        using var lease = await installer.OpenModelAsync(Id, Ct);
        Assert.NotNull(lease);
    }

    [Fact]
    public async Task A_model_without_recorded_identities_is_read_once_and_then_remembered()
    {
        var installer = await OpenAsync(Options() with { VerifyContentOnOpen = false });
        await InstallAsync(installer);
        var path = Path.Combine(Installed, "model.json");
        var record = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.True(record.Remove("verified"));
        File.WriteAllText(path, record.ToJsonString());

        (await installer.OpenModelAsync(Id, Ct))!.Dispose();

        Assert.Equal(FileIdentity.Of(Path.Combine(Installed, "model.onnx")), (string?)JsonNode.Parse(File.ReadAllText(path))!["verified"]!["model.onnx"]);
    }

    [Fact]
    public async Task A_folder_with_model_files_and_no_record_is_listed_verified_and_found_in_any_case()
    {
        CopyFolder(SourceFolder, Path.Combine(ModelsFolder, "Test-Model"));
        Directory.CreateDirectory(Path.Combine(ModelsFolder, "notes"));
        File.WriteAllText(Path.Combine(ModelsFolder, "notes", "fake.gguf"), "text");
        var installer = await OpenAsync();

        var found = Assert.Single(await installer.ListUnrecordedModelsAsync(Ct));
        Assert.Equal(("Test-Model", Id, Id), (found.Name, found.ModelId, found.CatalogModel?.Id));
        Assert.Equal(["model.onnx"], found.ModelFiles);
        var verification = await installer.VerifyAsync("TEST-model", Ct);
        Assert.True(verification!.IsValid);
        Assert.Equal(Model.Files.Select(file => file.Sha256), verification.Files.Select(file => file.ActualSha256));
        Assert.Empty(await installer.ListModelsAsync(Ct));

        Assert.False((await InstallAsync(installer)).AlreadyInstalled);
        Assert.Equal(ModelState.Usable, (await installer.GetStatusAsync("Test-Model", verifyContent: true, Ct)).State);
        Assert.Equal(Id, Assert.Single(await installer.ListModelsAsync(Ct)).Model.Id);
        Assert.Empty(await installer.ListUnrecordedModelsAsync(Ct));
    }

    [Fact]
    public async Task A_changed_and_a_missing_file_fail_the_verification_and_a_copied_file_is_identified()
    {
        var installer = await OpenAsync();
        Assert.Null(await installer.VerifyAsync(Id, Ct));
        CopyFolder(SourceFolder, Installed);
        File.Delete(Path.Combine(Installed, "data", "tokenizer.json"));
        File.WriteAllBytes(Path.Combine(Installed, "model.onnx"), new byte[Weights.Length]);

        var verification = await installer.VerifyAsync(Id, Ct);

        Assert.False(verification!.IsValid);
        Assert.Null(verification.Files[1].ActualSha256);
        var copy = Path.Combine(Root, "renamed.bin");
        File.WriteAllBytes(copy, Weights);
        var identified = await installer.IdentifyFileAsync(copy, cancellationToken: Ct);
        Assert.Equal((Id, "model.onnx", Model.Files[0].Sha256), (identified.Model?.Id, identified.File?.Path, identified.Sha256));
        Assert.Null((await installer.IdentifyFileAsync(Path.Combine(Installed, "model.onnx"), cancellationToken: Ct)).Model);
    }

    [Fact]
    public async Task Loose_files_found_outside_the_models_folder_are_adopted_by_their_content_without_being_touched()
    {
        var installer = await OpenAsync();
        var modelCopy = Path.Combine(Root, "found.onnx");
        var secondCopy = Path.Combine(Root, "found.json");
        File.WriteAllBytes(modelCopy, Weights);
        File.Copy(Path.Combine(SourceFolder, "data", "tokenizer.json"), secondCopy);

        // The model has another file of its own (the tokenizer): adopting the weights alone is not enough.
        Assert.Null(await installer.AdoptFileAsync(modelCopy, cancellationToken: Ct));
        var unknown = Path.Combine(Root, "unknown.bin");
        File.WriteAllBytes(unknown, [1, 2, 3]);
        Assert.Null(await installer.AdoptFileAsync(unknown, cancellationToken: Ct));

        var result = await installer.AdoptFileAsync(modelCopy, secondCopy, cancellationToken: Ct);

        Assert.Equal(Id, result?.Model.Id);
        Assert.Equal(ModelState.Usable, (await installer.GetStatusAsync(Id, verifyContent: true, Ct)).State);
        Assert.Equal(Weights, File.ReadAllBytes(Path.Combine(Installed, "model.onnx")));
        Assert.True(File.Exists(modelCopy));
        Assert.True(File.Exists(secondCopy));
    }

    [Fact]
    public async Task An_unpinned_projector_file_in_the_folder_makes_verification_unknown_not_valid()
    {
        var installer = await OpenAsync();
        await InstallAsync(installer);
        File.WriteAllBytes(Path.Combine(Installed, "mmproj-model-f16.gguf"), Gguf("clip"));

        var verification = await installer.VerifyAsync(Id, Ct);

        Assert.Equal(["mmproj-model-f16.gguf"], verification!.UnpinnedFiles);
        Assert.Equal(ModelVerificationState.Unknown, verification.State);
        Assert.False(verification.IsValid);
    }

    [Fact]
    public async Task A_catalog_models_folder_is_judged_by_the_catalog_manifest_never_by_a_stale_record()
    {
        var installer = await OpenAsync();
        await InstallAsync(installer);
        var path = Path.Combine(Installed, "model.json");
        var record = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        // As another application sharing the folder, or an earlier catalog revision, could have left behind.
        record["model"]!["files"]![0]!["sha256"] = new string('0', 64);
        File.WriteAllText(path, record.ToJsonString());

        var verification = await installer.VerifyAsync(Id, Ct);

        Assert.Equal(Model.Files.Select(file => file.Sha256), verification!.Files.Select(file => file.ExpectedSha256));
        Assert.True(verification.IsValid);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_model_is_used_where_it_lies_and_nothing_is_written_there(bool insideModelsFolder)
    {
        var folder = insideModelsFolder ? Installed : Shared;
        CopyFolder(SourceFolder, folder);
        var before = Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order().ToArray();
        var installer = await OpenAsync(Options() with { ReferencesFolder = Path.Combine(Root, "own"), VerifyContentOnOpen = false });

        Assert.Equal(folder, (await installer.AdoptInPlaceAsync(Model, folder, cancellationToken: Ct)).Folder);

        Assert.Equal(before, Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order().ToArray());
        Assert.Equal(folder, (await installer.GetStatusAsync(Id, verifyContent: true, Ct)).Folder);
        using (var lease = await installer.OpenModelAsync(Id, Ct))
        {
            Assert.Equal(folder, lease!.Folder);
        }
        var entry = Assert.Single(await installer.ListModelsAsync(Ct));
        Assert.Equal((true, folder), (entry.IsReference, entry.Folder));
        Assert.True(await installer.RemoveAsync(Id, Ct));
        Assert.Equal(before, Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order().ToArray());
        Assert.Empty(await installer.ListModelsAsync(Ct));
        Assert.False(File.Exists(Path.Combine(Root, "own", Id + ".json")));
    }

    [Fact]
    public async Task A_folder_with_a_changed_file_is_not_adopted()
    {
        CopyFolder(SourceFolder, Shared);
        File.WriteAllBytes(Path.Combine(Shared, "model.onnx"), new byte[Weights.Length]);
        var installer = await OpenAsync();
        var exception = await Assert.ThrowsAsync<ModelException>(async () => await installer.AdoptInPlaceAsync(Model, Shared, cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.ModelFileCorrupt, exception.ErrorCode);
        Assert.Equal(ModelState.Missing, (await installer.GetStatusAsync(Id, false, Ct)).State);
    }

    [Fact]
    public async Task A_partial_download_says_what_it_was_and_is_continued_from_that_alone()
    {
        var own = Path.Combine(Root, "mine");
        var options = Options() with { PartialDownloadsFolder = own };
        var installer = await OpenAsync(options);
        await Assert.ThrowsAsync<ModelException>(async () => await InstallAsync(installer, new Cut(Weights, 1000)));
        Assert.False(Directory.Exists(Path.Combine(ModelsFolder, ".engine-downloads")));

        var later = await OpenAsync(options with { Catalog = new ModelCatalog([]) });
        var partial = Assert.Single(await later.ListPartialDownloadsAsync(Ct));
        Assert.Equal(("owner/name", new string('a', 40)), (partial.Manifest!.Repository, partial.Manifest.Revision));
        Assert.Equal(new PartialModelFile("model.onnx", Model.Files[0].Sha256, Weights.Length, 1000), partial.Files[0]);

        await later.InstallManifestAsync(partial.Manifest, new Cut(Weights, int.MaxValue, Tokenizer), cancellationToken: Ct);
        Assert.False(Directory.Exists(Path.Combine(own, Id)));
        AssertInstalled();
    }

    [Fact]
    public async Task Only_the_installers_own_files_are_discarded_in_a_folder_of_the_host()
    {
        var own = Path.Combine(Root, "mine");
        var installer = await OpenAsync(Options() with { PartialDownloadsFolder = own });
        await Assert.ThrowsAsync<ModelException>(async () => await InstallAsync(installer, new Cut(Weights, 1000)));
        var other = Path.Combine(own, Id, "notes.txt");
        File.WriteAllText(other, "mine");

        await installer.DiscardPartialDownloadAsync(Id, Ct);

        Assert.Equal([other], Directory.GetFiles(Path.Combine(own, Id)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("downloads")]
    [InlineData(".locks")]
    public async Task A_folder_of_the_host_cannot_be_one_of_the_models(string inside)
    {
        var folder = Path.GetFullPath(Path.Combine(ModelsFolder, inside));
        await Assert.ThrowsAsync<ArgumentException>(async () => await OpenAsync(Options() with { PartialDownloadsFolder = folder }));
        await Assert.ThrowsAsync<ArgumentException>(async () => await OpenAsync(Options() with { ReferencesFolder = folder }));
    }

    [Fact]
    public async Task A_partial_file_of_the_application_is_continued_only_for_the_same_version()
    {
        var installer = await OpenAsync();
        var mine = Path.Combine(Root, "mine.part");
        File.WriteAllBytes(mine, Weights[..5000]);
        var sha256 = Model.Files[0].Sha256;

        Assert.Equal(PartialImportResult.OtherVersion, await installer.ImportPartialDownloadAsync(Model, "model.onnx", mine, new string('0', 64), Ct));
        Assert.Equal(PartialImportResult.Unusable, await installer.ImportPartialDownloadAsync(Model, "model.onnx", mine + "x", sha256, Ct));
        Assert.Empty(await installer.ListPartialDownloadsAsync(Ct));
        Assert.Equal(PartialImportResult.Imported, await installer.ImportPartialDownloadAsync(Model, "model.onnx", mine, sha256, Ct));
        Assert.Equal(PartialImportResult.KeptExisting, await installer.ImportPartialDownloadAsync(Model, "model.onnx", mine, sha256, Ct));
        Assert.True(File.Exists(mine));

        var source = new Cut(Weights, int.MaxValue, Tokenizer);
        await InstallAsync(installer, source);
        Assert.Equal(5000, source.FirstOffset);
        AssertInstalled();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_new_GGUF_file_is_checked_before_it_replaces_the_installed_one(bool resumable)
    {
        var good = Gguf("llama");
        var broken = "not a model, although its checksum is the described one"u8.ToArray();
        ModelManifest Manifest(byte[] content) => new()
        {
            Id = Id, EngineFormat = ModelFormats.GgufChat, Licence = new ModelLicence("MIT"), Files = [FileOf("model.gguf", content)],
        };
        var installer = await OpenAsync(Options() with { Catalog = new ModelCatalog([]), SupportedEngineFormats = [ModelFormats.GgufChat] });
        await installer.InstallManifestAsync(Manifest(good), new Cut(good, int.MaxValue), cancellationToken: Ct);

        foreach (var content in new[] { broken, good[..^8] })
        {
            IModelSource source = new Cut(content, int.MaxValue) { SupportsResume = resumable };
            await FailsAsync(EngineMessageCodes.ModelFileNotGguf, () => installer.InstallManifestAsync(Manifest(content), source, cancellationToken: Ct));
            Assert.Equal(good, File.ReadAllBytes(Path.Combine(Installed, "model.gguf")));
            Assert.Empty(await installer.ListPartialDownloadsAsync(Ct));
        }
        Assert.Equal(ModelState.Usable, (await installer.GetStatusAsync(Id, verifyContent: true, Ct)).State);
    }

    [Theory]
    // Another length and the same length as the installed file.
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_that_is_no_GGUF_file_over_an_installed_one_is_named_as_such(bool sameLength)
    {
        var good = Gguf("llama");
        var manifest = new ModelManifest
        {
            Id = Id, EngineFormat = ModelFormats.GgufChat, Licence = new ModelLicence("MIT"), Files = [FileOf("model.gguf", good)],
        };
        var installer = await OpenAsync(Options() with { Catalog = new ModelCatalog([]), SupportedEngineFormats = [ModelFormats.GgufChat] });
        await installer.InstallManifestAsync(manifest, new Cut(good, int.MaxValue), cancellationToken: Ct);
        var file = Path.Combine(Installed, "model.gguf");
        File.WriteAllBytes(file, sameLength ? new byte[good.Length] : "not a model"u8.ToArray());

        var opened = await Assert.ThrowsAsync<ModelException>(async () => await installer.OpenModelAsync(Id, Ct));
        var adopted = await Assert.ThrowsAsync<ModelException>(
            async () => await installer.AdoptInPlaceAsync(manifest, Installed, cancellationToken: Ct));

        foreach (var exception in new[] { opened, adopted })
        {
            Assert.Equal(EngineMessageCodes.ModelFileNotGguf, exception.ErrorCode);
            Assert.Equal("The model file model.gguf is not a valid GGUF file.", exception.Message);
        }

        // A GGUF file with another content stays a mismatch of size or checksum.
        File.WriteAllBytes(file, Gguf("qwen3"));
        var changed = await Assert.ThrowsAsync<ModelException>(async () => await installer.OpenModelAsync(Id, Ct));
        Assert.Equal(EngineMessageCodes.ModelFileCorrupt, changed.ErrorCode);
    }

    /// <summary>Delivers the first file from the asked offset, at most up to <paramref name="end"/>, and the second one whole.</summary>
    private sealed class Cut(byte[] content, int end, byte[]? second = null) : IModelSource
    {
        public bool SupportsResume { get; init; } = true;

        public long? FirstOffset { get; private set; }

        public ValueTask<ModelContent> OpenAsync(ModelManifest model, ModelFile file, long offset, CancellationToken cancellationToken)
        {
            if (file != model.Files[0] && file.Path != model.Files[0].Path)
            {
                return ValueTask.FromResult(new ModelContent(new MemoryStream(second![(int)offset..]), offset));
            }
            FirstOffset ??= offset;
            return ValueTask.FromResult(new ModelContent(new MemoryStream(content[(int)offset..Math.Min(end, content.Length)]), offset));
        }
    }
}
