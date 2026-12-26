// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Models.Tests;

/// <summary>A models folder and a source folder with one small model, both removed at the end.</summary>
public abstract class ModelFixture : IDisposable
{
    protected const string Id = "test-model";

    protected ModelFixture()
    {
        Weights = RandomNumberGenerator.GetBytes(400_000);
        Tokenizer = "{\"version\":\"1.0\"}"u8.ToArray();
        Model = new ModelManifest
        {
            Id = Id,
            EngineFormat = ModelFormats.OnnxEmbedding,
            Licence = new ModelLicence("MIT"),
            Repository = "owner/name",
            Revision = new string('a', 40),
            Files = [FileOf("model.onnx", Weights) with { RemotePath = "onnx/model.onnx" }, FileOf("data/tokenizer.json", Tokenizer)],
        };
        Directory.CreateDirectory(Path.Combine(SourceFolder, "data"));
        File.WriteAllBytes(Path.Combine(SourceFolder, "model.onnx"), Weights);
        File.WriteAllBytes(Path.Combine(SourceFolder, "data", "tokenizer.json"), Tokenizer);
    }

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected string Root { get; } = Directory.CreateTempSubdirectory("engine-models-").FullName;

    protected string ModelsFolder => Path.Combine(Root, "models");

    protected string SourceFolder => Path.Combine(Root, "source");

    protected string Installed => Path.Combine(ModelsFolder, Id);

    protected byte[] Weights { get; }

    protected byte[] Tokenizer { get; }

    protected ModelManifest Model { get; set; }

    protected RecordingEventSink Events { get; } = new();

    public virtual void Dispose()
    {
        Directory.Delete(Root, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>A GGUF file with one value and one tensor, whose data starts 16 bytes before the end.</summary>
    protected static byte[] Gguf(string architecture)
    {
        var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        void Text(string text)
        {
            writer.Write((ulong)text.Length);
            writer.Write(Encoding.ASCII.GetBytes(text));
        }
        writer.Write("GGUF"u8);
        writer.Write(3u);
        writer.Write(1UL);
        writer.Write(1UL);
        Text("general.architecture");
        writer.Write(8u);
        Text(architecture);
        Text("weight");
        writer.Write(1u);
        writer.Write(4UL);
        writer.Write(0u);
        writer.Write(8UL);
        writer.Write(new byte[16]);
        return bytes.ToArray();
    }

    protected static ModelFile FileOf(string path, byte[] content) =>
        new(path, Convert.ToHexStringLower(SHA256.HashData(content)), content.Length);

    protected ModelInstallerOptions Options() => new()
    {
        ModelsFolder = ModelsFolder,
        Catalog = new ModelCatalog([Model]),
        SearchModelId = Id,
        FreeSpaceReserveBytes = 0,
        Events = Events,
    };

    private protected ValueTask<ModelInstaller> OpenAsync(ModelInstallerOptions? options = null, ModelDisk? disk = null) =>
        ModelInstaller.OpenAsync(options ?? Options(), disk ?? new ModelDisk(), Ct);

    protected async Task<ModelState> StateAsync(bool verifyContent = true) =>
        (await (await OpenAsync()).GetSearchModelStatusAsync(verifyContent, Ct)).State;

    protected static async Task<ModelException> FailsAsync(string code, Func<ValueTask<ModelInstallResult>> install)
    {
        var exception = await Assert.ThrowsAsync<ModelException>(async () => await install());
        Assert.Equal(code, exception.ErrorCode);
        return exception;
    }

    /// <summary>The model is installed with exactly its files, and nothing is left of the work.</summary>
    protected void AssertInstalled()
    {
        Assert.Equal(Weights, File.ReadAllBytes(Path.Combine(Installed, "model.onnx")));
        Assert.Equal(Tokenizer, File.ReadAllBytes(Path.Combine(Installed, "data", "tokenizer.json")));
        Assert.Equal(3, Directory.GetFiles(Installed, "*", SearchOption.AllDirectories).Length);
        AssertNoLeftovers();
    }

    protected void AssertNoLeftovers(bool exceptDownloads = false)
    {
        foreach (var folder in exceptDownloads ? [".engine-staging", ".replaced"] : new[] { ".engine-staging", ".replaced", ".engine-downloads" })
        {
            var path = Path.Combine(ModelsFolder, folder);
            Assert.True(!Directory.Exists(path) || Directory.GetFileSystemEntries(path).Length == 0, folder + " is not empty.");
        }
    }

    protected static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var folder in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        }
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories).Where(file => !file.EndsWith(".lock", StringComparison.Ordinal)))
        {
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
        }
    }
}

/// <summary>Reports at once, on the thread of the installer.</summary>
internal sealed class Progress(Action<ModelInstallProgress> report) : IProgress<ModelInstallProgress>
{
    public void Report(ModelInstallProgress value) => report(value);
}
