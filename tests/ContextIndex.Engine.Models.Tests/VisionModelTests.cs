// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;

namespace ContextIndex.Engine.Models.Tests;

/// <summary>
/// A vision model is one catalog entry with two files, the weights (<see cref="ModelFileRoles.Model"/>) and the image projector
/// (<see cref="ModelFileRoles.Projector"/>): both are installed and checked together, removed together, and a half-installed entry is repaired.
/// </summary>
public sealed class VisionModelTests : ModelFixture
{
    private readonly byte[] _weights = Gguf("qwen3vl");
    private readonly byte[] _projector = Gguf("clip");

    public VisionModelTests()
    {
        Model = Model with
        {
            EngineFormat = ModelFormats.GgufChat,
            Files =
            [
                FileOf("model.gguf", _weights) with { RemotePath = "Qwen3-VL-Q4_K_M.gguf", Role = ModelFileRoles.Model },
                FileOf("mmproj.gguf", _projector) with { RemotePath = "mmproj-Qwen3-VL-F16.gguf", Role = ModelFileRoles.Projector },
            ],
        };
        File.Delete(Path.Combine(SourceFolder, "model.onnx"));
        File.WriteAllBytes(Path.Combine(SourceFolder, "model.gguf"), _weights);
        File.WriteAllBytes(Path.Combine(SourceFolder, "mmproj.gguf"), _projector);
    }

    private string WeightsPath => Path.Combine(Installed, "model.gguf");

    private string ProjectorPath => Path.Combine(Installed, "mmproj.gguf");

    private async Task<ModelInstaller> InstalledAsync()
    {
        var installer = await OpenAsync(Options() with { SupportedEngineFormats = [ModelFormats.GgufChat] });
        await installer.InstallAsync(Id, IModelSource.FromDirectory(SourceFolder), cancellationToken: Ct);
        return installer;
    }

    private static string Sha256Of(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    [Fact]
    public async Task Installing_the_entry_gives_both_files_and_checks_both_against_their_own_checksum()
    {
        var installer = await InstalledAsync();

        Assert.Equal(_weights, File.ReadAllBytes(WeightsPath));
        Assert.Equal(_projector, File.ReadAllBytes(ProjectorPath));
        Assert.Equal(Model.FileOf(ModelFileRoles.Model)!.Sha256, Sha256Of(WeightsPath));
        Assert.Equal(Model.FileOf(ModelFileRoles.Projector)!.Sha256, Sha256Of(ProjectorPath));
        Assert.NotEqual(Model.Files[0].Sha256, Model.Files[1].Sha256);
        var verification = (await installer.VerifyAsync(Id, Ct))!;
        Assert.True(verification.IsValid);
        Assert.Equal(["mmproj.gguf", "model.gguf"], verification.Files.Select(file => file.Path).Order(StringComparer.Ordinal));
        Assert.Equal(ModelState.Usable, (await installer.GetStatusAsync(Id, verifyContent: true, Ct)).State);
        using var lease = await installer.OpenModelAsync(Id, Ct);
        Assert.Equal(["mmproj.gguf", "model.gguf"], lease!.CheckedFiles!.Order(StringComparer.Ordinal));
        var entry = Assert.Single(await installer.ListModelsAsync(Ct));
        Assert.Equal(Id, entry.Model.Id);
        AssertNoLeftovers();
    }

    [Theory]
    [InlineData("model.gguf")]
    [InlineData("mmproj.gguf")]
    public async Task A_source_with_a_changed_file_installs_nothing(string changed)
    {
        // Same size and a valid GGUF, but other bytes: only the checksum can tell.
        var copy = changed == "model.gguf" ? _weights.ToArray() : _projector.ToArray();
        copy[^1] ^= 0xFF;
        File.WriteAllBytes(Path.Combine(SourceFolder, changed), copy);
        var installer = await OpenAsync(Options() with { SupportedEngineFormats = [ModelFormats.GgufChat] });

        var exception = await Assert.ThrowsAsync<ModelException>(
            async () => await installer.InstallAsync(Id, IModelSource.FromDirectory(SourceFolder), cancellationToken: Ct));

        Assert.Equal(EngineMessageCodes.ModelFileCorrupt, exception.ErrorCode);
        Assert.False(Directory.Exists(Installed));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Removing_the_entry_removes_both_files()
    {
        var installer = await InstalledAsync();
        Assert.True(File.Exists(WeightsPath) && File.Exists(ProjectorPath));

        Assert.True(await installer.RemoveAsync(Id, Ct));

        Assert.False(File.Exists(WeightsPath));
        Assert.False(File.Exists(ProjectorPath));
        Assert.False(Directory.Exists(Installed));
        Assert.Empty(await installer.ListModelsAsync(Ct));
        Assert.Equal(ModelState.Missing, (await installer.GetStatusAsync(Id, verifyContent: true, Ct)).State);
        AssertNoLeftovers();
    }

    public enum Damage
    {
        ProjectorMissing,
        WeightsMissing,
        ProjectorTruncated,
        ProjectorOtherBytes,
        WeightsOtherBytes,
    }

    [Theory]
    [InlineData(Damage.ProjectorMissing)]
    [InlineData(Damage.WeightsMissing)]
    [InlineData(Damage.ProjectorTruncated)]
    [InlineData(Damage.ProjectorOtherBytes)]
    [InlineData(Damage.WeightsOtherBytes)]
    public async Task A_half_installed_entry_is_found_out_and_repaired_by_installing_again(Damage damage)
    {
        var installer = await InstalledAsync();
        var (path, other) = damage switch
        {
            Damage.ProjectorMissing => (ProjectorPath, null),
            Damage.WeightsMissing => (WeightsPath, null),
            Damage.ProjectorTruncated => (ProjectorPath, _projector[..^3]),
            Damage.ProjectorOtherBytes => (ProjectorPath, [.. _projector[..^1], (byte)(_projector[^1] ^ 0xFF)]),
            _ => (WeightsPath, [.. _weights[..^1], (byte)(_weights[^1] ^ 0xFF)]),
        };
        if (other is null)
        {
            File.Delete(path);
        }
        else
        {
            File.WriteAllBytes(path, other);
        }
        var damagedSize = path == ProjectorPath ? _projector.Length : _weights.Length;

        // Not silently accepted as installed, with the content check, and for the damages that change a name or a size also without it.
        Assert.Equal(ModelState.Corrupt, (await installer.GetStatusAsync(Id, verifyContent: true, Ct)).State);
        if (damage is not (Damage.ProjectorOtherBytes or Damage.WeightsOtherBytes))
        {
            Assert.Equal(ModelState.Corrupt, (await installer.GetStatusAsync(Id, verifyContent: false, Ct)).State);
        }
        Assert.False((await installer.VerifyAsync(Id, Ct))!.IsValid);
        var exception = await Assert.ThrowsAsync<ModelException>(async () => await installer.OpenModelAsync(Id, Ct));
        Assert.Equal(EngineMessageCodes.ModelFileCorrupt, exception.ErrorCode);

        var result = await installer.InstallAsync(Id, IModelSource.FromDirectory(SourceFolder), cancellationToken: Ct);

        Assert.False(result.AlreadyInstalled);
        Assert.Equal(_weights, File.ReadAllBytes(WeightsPath));
        Assert.Equal(_projector, File.ReadAllBytes(ProjectorPath));
        Assert.Equal(damagedSize, Events.OfType<ModelInstallFinished>()[^1].TransferredBytes);
        Assert.True((await installer.VerifyAsync(Id, Ct))!.IsValid);
        Assert.Equal(ModelState.Usable, (await installer.GetStatusAsync(Id, verifyContent: true, Ct)).State);
        using var lease = await installer.OpenModelAsync(Id, Ct);
        Assert.NotNull(lease);
        AssertNoLeftovers();
    }

    [Fact]
    public async Task A_complete_entry_is_not_installed_again()
    {
        var installer = await InstalledAsync();

        var result = await installer.InstallAsync(Id, IModelSource.FromDirectory(SourceFolder), cancellationToken: Ct);

        Assert.True(result.AlreadyInstalled);
    }

    [Fact]
    public void The_memory_estimate_counts_the_projector_besides_the_weights()
    {
        var text = Model with { Files = [Model.Files[0]], Chat = Facts() };
        var vision = Model with { Chat = Facts() };

        var withoutImages = text.EstimateChatMemory(4096)!;
        var withImages = vision.EstimateChatMemory(4096)!;

        Assert.Equal(Model.Files[1].SizeBytes, withImages.ProjectorBytes);
        Assert.Equal(Model.Files[0].SizeBytes, withImages.WeightsBytes);
        Assert.Equal(0, withoutImages.ProjectorBytes);
        Assert.Equal(withoutImages.TotalBytes + Model.Files[1].SizeBytes, withImages.TotalBytes);
        Assert.Equal(Model.TotalBytes + withImages.CacheBytes + withImages.OverheadBytes, withImages.TotalBytes);
    }

    private static ChatModelFacts Facts() => new()
    {
        ContextTokens = 32768, Layers = 36, KeyValueHeads = 8, HeadSize = 128, AttentionHeads = 32, EmbeddingLength = 4096, VocabularyTokens = 151936,
    };
}
