// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text.Json;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>Models that another installer than the one of the engine has put into the folder and recorded.</summary>
public sealed class ModelFileRecordsTests : IDisposable
{
    private const string Weights = "model.onnx";
    private const string Tokenizer = "tokenizer.json";

    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private sealed class Records(Func<string, string, IReadOnlyList<ModelFileRecord>?> read) : IModelFileRecords
    {
        public int Reads { get; private set; }

        public ValueTask<IReadOnlyList<ModelFileRecord>?> ReadAsync(string modelId, string folder, CancellationToken cancellationToken = default)
        {
            Reads++;
            return ValueTask.FromResult(read(modelId, folder));
        }
    }

    /// <summary>The record of a file as it is now.</summary>
    private ModelFileRecord RecordOf(string path)
    {
        var content = File.ReadAllBytes(Path.Combine(_files.Folder, path));
        return new ModelFileRecord(path, Convert.ToHexStringLower(SHA256.HashData(content)), content.Length);
    }

    private FolderModelSource Source(params ModelFileRecord[] files) => new(_files.Root, new Records((_, _) => files));

    private void WriteInstallerRecord(params ModelFileRecord[] files) => File.WriteAllText(
        Path.Combine(_files.Folder, "model.json"),
        JsonSerializer.Serialize(new { model = new { files = files.Select(file => new { path = file.Path, sha256 = file.Sha256, sizeBytes = file.SizeBytes }) } }));

    private static async Task InvalidAsync(FolderModelSource source, string reason)
    {
        var exception = await Assert.ThrowsAsync<EmbeddingException>(async () => await source.OpenModelAsync(TestModel.Id, Ct));
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, exception.ErrorCode);
        Assert.Equal(reason, exception.EngineMessage.Args["Reason"]);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_record_changes_neither_the_space_nor_a_vector()
    {
        await using var before = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source);
        await using var after = new OnnxEmbeddingProvider(TestModel.Definition, Source(RecordOf(Weights), RecordOf(Tokenizer)));
        string[] texts = ["red green", "blue", "green green red"];
        var expected = await before.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
        var actual = await after.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
        Assert.Equal(before.Space.Id, after.Space.Id);
        Assert.Equal(before.ProbeKey, after.ProbeKey);
        Assert.All(expected.Zip(actual), pair =>
        {
            Assert.Null(pair.First.Error);
            Assert.Equal(pair.First.Vector.ToArray(), pair.Second.Vector.ToArray());
        });
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_provider_loads_no_file_that_the_record_does_not_name()
    {
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, Source(RecordOf(Tokenizer)));
        var exception = await Assert.ThrowsAsync<EmbeddingException>(() => provider.LoadAsync(Ct));
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, exception.ErrorCode);
    }

    [Fact]
    public async Task The_files_are_compared_before_every_load()
    {
        var weights = RecordOf(Weights);
        var records = new Records((id, folder) =>
        {
            Assert.Equal(TestModel.Id, id);
            Assert.Equal(_files.Folder, folder);
            return [weights with { Sha256 = weights.Sha256.ToUpperInvariant() }];
        });
        var source = new FolderModelSource(_files.Root, records);
        using (var lease = await source.OpenModelAsync(TestModel.Id, Ct))
        {
            Assert.Equal(_files.Folder, lease!.Folder);
            Assert.Equal([Weights], lease.CheckedFiles!);
        }
        // Same size, other weights.
        _files.WriteGraph(Weights, TestGraph.Plain, seed: 2);
        Assert.Equal(weights.SizeBytes, new FileInfo(Path.Combine(_files.Folder, Weights)).Length);
        await InvalidAsync(source, "checksum");
        Assert.Equal(2, records.Reads);
        await InvalidAsync(Source(RecordOf(Weights) with { SizeBytes = 1 }), "checksum");
    }

    [Fact]
    public async Task A_missing_file_is_an_error_and_nothing_is_fetched_or_written()
    {
        var source = Source(RecordOf(Weights), RecordOf(Tokenizer));
        File.Delete(Path.Combine(_files.Folder, Weights));
        await InvalidAsync(source, "checksum");
        Assert.Equal([_files.Folder, Path.Combine(_files.Folder, Tokenizer)], Directory.EnumerateFileSystemEntries(_files.Root, "*", SearchOption.AllDirectories).Order());
        Assert.DoesNotContain(
            typeof(IModelFileRecords).Assembly.GetReferencedAssemblies(), assembly => assembly.Name!.StartsWith("System.Net", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_model_the_application_has_no_record_of_is_checked_against_its_model_json()
    {
        var source = new FolderModelSource(_files.Root, new Records((_, _) => null));
        using (var unknown = await source.OpenModelAsync(TestModel.Id, Ct))
        {
            Assert.Null(unknown!.CheckedFiles);
        }
        WriteInstallerRecord(RecordOf(Weights));
        using (var known = await source.OpenModelAsync(TestModel.Id, Ct))
        {
            Assert.Equal([Weights], known!.CheckedFiles!);
        }
        WriteInstallerRecord(RecordOf(Weights) with { Sha256 = new string('0', 64) });
        await InvalidAsync(source, "checksum");
    }

    [Fact]
    public async Task The_record_of_the_application_goes_before_model_json()
    {
        Directory.CreateDirectory(Path.Combine(_files.Folder, "data"));
        File.WriteAllText(Path.Combine(_files.Folder, "data", "weights.bin"), "weights");
        File.WriteAllText(Path.Combine(_files.Folder, "model.json"), "{ damaged");
        using var lease = await Source(RecordOf(Weights), RecordOf("data/weights.bin")).OpenModelAsync(TestModel.Id, Ct);
        Assert.Equal(["data/weights.bin", Weights], lease!.CheckedFiles!.Order());
    }

    [Fact]
    public async Task An_empty_record_is_not_the_same_as_none()
    {
        using var lease = await Source().OpenModelAsync(TestModel.Id, Ct);
        Assert.Empty(lease!.CheckedFiles!);
    }

    public static TheoryData<string> UnsafePaths => new(
        "", "/", "..", "../outside.bin", "data/../../outside.bin", "data//weights.bin", "./model.onnx", "/etc/passwd", "C:/outside.bin", "C:outside.bin",
        "..\\outside.bin", "\\\\server\\share\\outside.bin", "model.onnx:stream", ".. /outside.bin", "model.onnx.", "model.onnx ", "model.onnx\0");

    /// <summary>The file outside exists and has the checksum of the record: only the path is wrong.</summary>
    [Theory]
    [MemberData(nameof(UnsafePaths))]
    public async Task A_path_that_leaves_the_folder_is_an_error_and_not_a_missing_record(string path)
    {
        File.Copy(Path.Combine(_files.Folder, Weights), Path.Combine(_files.Root, "outside.bin"));
        var file = RecordOf(Weights) with { Path = path };
        await InvalidAsync(Source(RecordOf(Tokenizer), file), "record");
        WriteInstallerRecord(RecordOf(Tokenizer), file);
        await InvalidAsync(new FolderModelSource(_files.Root), "record");
    }

    [Fact]
    public async Task A_record_without_a_checksum_or_size_is_an_error()
    {
        var good = RecordOf(Weights);
        ModelFileRecord?[] damaged =
        [
            null, good with { Path = null! }, good with { Sha256 = null! }, good with { Sha256 = "" }, good with { Sha256 = good.Sha256[1..] },
            good with { Sha256 = good.Sha256 + "0" }, good with { Sha256 = "g" + good.Sha256[1..] }, good with { Sha256 = "sha256:" + good.Sha256[7..] },
            good with { SizeBytes = -1 },
        ];
        foreach (var file in damaged)
        {
            await InvalidAsync(Source(file!), "record");
        }
    }

    [Fact]
    public async Task The_model_is_locked_and_held_from_the_reading_of_the_record_to_the_end_of_the_lease()
    {
        Directory.CreateDirectory(ModelFolderUse.LocksOf(_files.Root));
        bool Free()
        {
            using var alone = ModelFolderUse.TryBeginAlone(_files.Root, TestModel.Id);
            return alone is not null;
        }

        var weights = RecordOf(Weights);
        var freeWhileReading = true;
        var source = new FolderModelSource(_files.Root, new Records((_, _) =>
        {
            freeWhileReading = Free();
            return [weights];
        }));
        using (await source.OpenModelAsync(TestModel.Id, Ct))
        {
            Assert.False(freeWhileReading);
            Assert.False(Free());
            if (OperatingSystem.IsWindows())
            {
                Assert.Throws<IOException>(() => File.AppendAllText(Path.Combine(_files.Folder, Weights), "x"));
            }
        }
        Assert.True(Free());
        // A refused model is free as well.
        weights = weights with { SizeBytes = 1 };
        await InvalidAsync(source, "checksum");
        weights = weights with { Path = ".." };
        await InvalidAsync(source, "record");
        Assert.True(Free());
        File.Delete(Path.Combine(_files.Folder, Weights));
    }

    [Fact]
    public async Task A_record_that_cannot_be_read_ends_the_load()
    {
        Directory.CreateDirectory(ModelFolderUse.LocksOf(_files.Root));
        FolderModelSource Failing(Exception exception) => new(_files.Root, new Records((_, _) => throw exception));

        await InvalidAsync(Failing(new IOException("disk")), "not readable");
        await InvalidAsync(Failing(new UnauthorizedAccessException()), "not readable");
        await Assert.ThrowsAsync<JsonException>(async () => await Failing(new JsonException()).OpenModelAsync(TestModel.Id, Ct));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await Failing(new OperationCanceledException()).OpenModelAsync(TestModel.Id, Ct));
        using var alone = ModelFolderUse.TryBeginAlone(_files.Root, TestModel.Id);
        Assert.NotNull(alone);
    }

    [Fact]
    public async Task Only_a_model_with_a_folder_is_looked_up()
    {
        var records = new Records((_, _) => []);
        var source = new FolderModelSource(_files.Root, records);
        Assert.Null(await source.OpenModelAsync("absent", Ct));
        Assert.Null(await source.OpenModelAsync("../" + TestModel.Id, Ct));
        Assert.Equal(0, records.Reads);
        Assert.Throws<ArgumentNullException>(() => new FolderModelSource(_files.Root, null!));
    }
}
