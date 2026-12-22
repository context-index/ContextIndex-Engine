// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Models.Tests;

/// <summary>Several applications use one models folder, and not all of them use this installer.</summary>
public sealed class SharedFolderTests : ModelFixture
{
    private const string OtherFiles = "ModelFolderHasOtherFiles";

    private ValueTask<ModelInstallResult> InstallAsync(ModelInstaller installer) =>
        installer.InstallAsync(Id, IModelSource.FromDirectory(SourceFolder), cancellationToken: Ct);

    [Fact]
    public async Task Files_of_another_application_in_the_place_of_a_model_stay()
    {
        Directory.CreateDirectory(Installed);
        File.WriteAllText(Path.Combine(Installed, "model.onnx"), "another model");
        File.WriteAllText(Path.Combine(Installed, "notes.txt"), "mine");
        var installer = await OpenAsync();
        await FailsAsync(OtherFiles, () => InstallAsync(installer));
        Assert.Equal("another model", File.ReadAllText(Path.Combine(Installed, "model.onnx")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Installed, "notes.txt")));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task A_repair_does_not_delete_a_file_another_application_added()
    {
        var installer = await OpenAsync();
        await InstallAsync(installer);
        var added = Path.Combine(Installed, "data", "cache.bin");
        File.WriteAllText(added, "mine");
        File.WriteAllText(Path.Combine(Installed, "model.onnx"), "damaged");
        await FailsAsync(OtherFiles, () => InstallAsync(installer));
        Assert.Equal("mine", File.ReadAllText(added));
    }

    [Fact]
    public async Task A_record_of_another_application_is_not_overwritten()
    {
        CopyFolder(SourceFolder, Installed);
        var record = Path.Combine(Installed, "model.json");
        File.WriteAllText(record, "{\"name\":\"other\"}");
        var installer = await OpenAsync();
        await FailsAsync(OtherFiles, () => InstallAsync(installer));
        Assert.Equal("{\"name\":\"other\"}", File.ReadAllText(record));
    }

    [Fact]
    public async Task A_model_that_appears_during_the_download_is_not_deleted()
    {
        var installer = await OpenAsync();
        var progress = new Progress(value =>
        {
            if (value.Step == ModelInstallStep.Transferring && value.DoneBytes == value.TotalBytes)
            {
                Directory.CreateDirectory(Installed);
                File.WriteAllText(Path.Combine(Installed, "other.bin"), "mine");
            }
        });
        await FailsAsync(OtherFiles, () => installer.InstallFromDirectoryAsync(SourceFolder, Model, progress, Ct));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Installed, "other.bin")));
    }

    [Fact]
    public async Task Paused_downloads_of_another_application_stay()
    {
        string[] others = [Path.Combine(ModelsFolder, ".staging", Id, "weights.bin"), Path.Combine(ModelsFolder, ".downloads", Id, "model.gguf.partial")];
        foreach (var file in others)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "half");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-30));
        }
        await InstallAsync(await OpenAsync());
        Assert.All(others, file => Assert.True(File.Exists(file), file));
    }
}
