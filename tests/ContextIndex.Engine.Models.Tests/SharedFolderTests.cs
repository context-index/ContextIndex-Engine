// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Models.Tests;

/// <summary>Several applications use one models folder, and not all of them use this installer.</summary>
public sealed class SharedFolderTests : ModelFixture
{
    private const string OtherFiles = EngineMessageCodes.ModelFolderHasOtherFiles;

    /// <summary>The same id with other files.</summary>
    private ModelManifest NextVersion => Model with { Files = [FileOf("data/tokenizer.json", Tokenizer)] };

    private ModelInstallerOptions OptionsOf(string application, ModelManifest? model = null) =>
        Options() with { Application = application, Catalog = new ModelCatalog([model ?? Model]), InUseTimeout = TimeSpan.FromMilliseconds(300) };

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

    [Fact]
    public async Task Files_of_another_application_are_replaced_after_exactly_they_were_confirmed()
    {
        await InstallAsync(await OpenAsync(OptionsOf("One")));
        File.WriteAllText(Path.Combine(Installed, "notes.txt"), "mine");
        var asked = new List<ModelReplacement>();
        var answer = false;
        var updating = await OpenAsync(OptionsOf("Two", NextVersion) with
        {
            ConfirmReplaceAsync = (replacement, _) =>
            {
                asked.Add(replacement);
                return ValueTask.FromResult(answer);
            },
        });
        await FailsAsync(OtherFiles, () => InstallAsync(updating));
        answer = true;
        await InstallAsync(updating);
        Assert.Equal(2, asked.Count);
        Assert.All(asked, replacement =>
        {
            Assert.Equal("One", replacement.InstalledBy);
            Assert.Equal(["model.onnx", "notes.txt"], replacement.Files);
        });
        Assert.Equal(["data", "model.json"], Directory.GetFileSystemEntries(Installed).Select(Path.GetFileName).Order());
        AssertNoLeftovers();
    }

    [Fact]
    public async Task A_confirmation_does_not_cover_a_file_that_was_added_or_changed_after_it()
    {
        Directory.CreateDirectory(Installed);
        var notes = Path.Combine(Installed, "notes.txt");
        File.WriteAllText(notes, "mine");
        var installer = await OpenAsync(Options() with { ConfirmReplaceAsync = (_, _) => ValueTask.FromResult(true) });
        var progress = new Progress(value => File.WriteAllText(notes, "mine, and now longer"));
        await FailsAsync(OtherFiles, () => installer.InstallFromDirectoryAsync(SourceFolder, Model, progress, Ct));
        Assert.Equal("mine, and now longer", File.ReadAllText(notes));
        await InstallAsync(installer);
        AssertInstalled();
    }

    [Fact]
    public async Task A_file_of_the_model_that_another_application_changes_during_the_download_stays()
    {
        CopyFolder(SourceFolder, Installed);
        File.Delete(Path.Combine(Installed, "data", "tokenizer.json"));
        var weights = Path.Combine(Installed, "model.onnx");
        var progress = new Progress(value =>
        {
            if (value.Step == ModelInstallStep.Transferring && value.DoneBytes == value.TotalBytes)
            {
                File.WriteAllText(weights, "another version");
            }
        });
        var installer = await OpenAsync();
        await FailsAsync(OtherFiles, () => installer.InstallFromDirectoryAsync(SourceFolder, Model, progress, Ct));
        Assert.Equal("another version", File.ReadAllText(weights));
    }

    [Fact]
    public async Task A_name_that_differs_only_in_case_is_another_file_on_Linux()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The file systems of Windows and macOS usually ignore the case.");
        await InstallAsync(await OpenAsync());
        var other = Path.Combine(Installed, "Model.onnx");
        File.WriteAllText(other, "mine");
        File.WriteAllText(Path.Combine(Installed, "model.onnx"), "damaged");
        await FailsAsync(OtherFiles, async () => await InstallAsync(await OpenAsync()));
        Assert.Equal("mine", File.ReadAllText(other));
    }

    [Fact]
    public async Task An_application_updates_its_own_version_but_not_that_of_another()
    {
        await InstallAsync(await OpenAsync(OptionsOf("One")));
        await FailsAsync(OtherFiles, async () => await InstallAsync(await OpenAsync(OptionsOf("Two", NextVersion))));
        AssertInstalled();
        await InstallAsync(await OpenAsync(OptionsOf("One", NextVersion)));
        Assert.False(File.Exists(Path.Combine(Installed, "model.onnx")));
    }

    [Fact]
    public async Task A_repair_by_another_application_does_not_change_whose_model_it_is()
    {
        await InstallAsync(await OpenAsync(OptionsOf("One")));
        File.WriteAllText(Path.Combine(Installed, "model.onnx"), "damaged");
        await InstallAsync(await OpenAsync(OptionsOf("Two")));
        AssertInstalled();
        await FailsAsync(OtherFiles, async () => await InstallAsync(await OpenAsync(OptionsOf("Two", NextVersion))));
    }

    [Fact]
    public async Task A_complete_model_of_another_application_is_used_but_stays_its_own()
    {
        CopyFolder(SourceFolder, Installed);
        var source = new FolderWithoutFiles();
        await (await OpenAsync(OptionsOf("One"))).InstallAsync(Id, source, cancellationToken: Ct);
        AssertInstalled();
        Assert.Equal(ModelState.Usable, await StateAsync());
        await FailsAsync(OtherFiles, async () => await InstallAsync(await OpenAsync(OptionsOf("One", NextVersion))));
        AssertInstalled();
    }

    [Fact]
    public async Task A_model_in_use_is_not_replaced_and_its_download_is_kept()
    {
        await InstallAsync(await OpenAsync(OptionsOf("One")));
        var newer = Model with { Files = [FileOf("model.onnx", Tokenizer) with { RemotePath = "data/tokenizer.json" }] };
        var source = new ResumableSource(SourceFolder);
        var updating = await OpenAsync(OptionsOf("One", newer));
        using (var lease = await (await OpenAsync()).OpenModelAsync(Id, Ct))
        {
            Assert.Equal(Installed, lease!.Folder);
            Assert.Equal(Model.Files.Select(file => file.Path).Order(), lease.CheckedFiles!.Order());
            await FailsAsync(EngineMessageCodes.ModelInUse, () => updating.InstallAsync(Id, source, cancellationToken: Ct));
            Assert.Equal(Weights, File.ReadAllBytes(Path.Combine(Installed, "model.onnx")));
            AssertNoLeftovers(exceptDownloads: true);
        }
        await updating.InstallAsync(Id, source, cancellationToken: Ct);
        Assert.Equal(1, source.Opened);
        Assert.Equal(Tokenizer, File.ReadAllBytes(Path.Combine(Installed, "model.onnx")));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task An_installation_waits_for_a_short_use()
    {
        await InstallAsync(await OpenAsync(OptionsOf("One")));
        var updating = await OpenAsync(OptionsOf("One", NextVersion) with { InUseTimeout = TimeSpan.FromMinutes(1) });
        Task<ModelInstallResult> update;
        using (await (await OpenAsync()).OpenModelAsync(Id, Ct))
        {
            update = InstallAsync(updating).AsTask();
            await Task.Delay(300, Ct);
            Assert.False(update.IsCompleted);
            Assert.Equal(ModelState.Usable, await StateAsync());
        }
        Assert.False((await update.WaitAsync(TimeSpan.FromSeconds(30), Ct)).AlreadyInstalled);
    }

    [Fact]
    public async Task Only_an_intact_model_is_opened()
    {
        var installer = await OpenAsync();
        Assert.Null(await installer.OpenModelAsync(Id, Ct));
        Assert.Null(await installer.OpenModelAsync("../outside", Ct));
        await InstallAsync(installer);
        (await installer.OpenModelAsync(Id, Ct))!.Dispose();
        // The same size: only the checksum shows it.
        File.WriteAllBytes(Path.Combine(Installed, "model.onnx"), new byte[Weights.Length]);
        var exception = await Assert.ThrowsAsync<ModelException>(async () => await installer.OpenModelAsync(Id, Ct));
        Assert.Equal(EngineMessageCodes.ModelFileCorrupt, exception.ErrorCode);
        // Nothing stays open.
        Directory.Delete(Installed, recursive: true);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("line\nbreak")]
    public Task A_name_that_is_not_plain_is_refused(string application) =>
        Assert.ThrowsAsync<ArgumentException>(async () => await OpenAsync(Options() with { Application = application }));

    [Fact]
    public async Task Two_processes_install_a_model_once()
    {
        using var first = await OtherApp.StartAsync(this, "install");
        using var second = await OtherApp.StartAsync(this, "install");
        first.Continue();
        second.Continue();
        string?[] results = [await first.ReadAsync(), await second.ReadAsync()];
        Assert.Equal(["found", "installed"], results.Order());
        AssertInstalled();
    }

    [Fact]
    public async Task A_process_that_is_killed_during_the_transfer_leaves_no_lock_and_no_model()
    {
        using (var other = await OtherApp.StartAsync(this, "stall"))
        {
            Assert.Equal(ModelState.Missing, await StateAsync());
            other.Kill();
        }
        var installer = await OpenAsync();
        Assert.Equal(ModelState.Missing, await StateAsync());
        await InstallAsync(installer).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Ct);
        AssertInstalled();
    }

    [Fact]
    public async Task A_model_another_process_uses_is_not_replaced_until_that_process_ends()
    {
        await InstallAsync(await OpenAsync(OptionsOf("One")));
        var updating = await OpenAsync(OptionsOf("One", NextVersion));
        using (var other = await OtherApp.StartAsync(this, "hold"))
        {
            await FailsAsync(EngineMessageCodes.ModelInUse, () => InstallAsync(updating));
            AssertInstalled();
            other.Kill();
        }
        await InstallAsync(updating);
        Assert.False(File.Exists(Path.Combine(Installed, "model.onnx")));
    }

    private sealed class FolderWithoutFiles : IModelSource
    {
        public bool SupportsResume => false;

        public ValueTask<ModelContent> OpenAsync(ModelManifest model, ModelFile file, long offset, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Nothing is transferred.");
    }

    /// <summary>A folder that can continue, like a server.</summary>
    private sealed class ResumableSource(string folder) : IModelSource
    {
        public int Opened { get; private set; }

        public bool SupportsResume => true;

        public ValueTask<ModelContent> OpenAsync(ModelManifest model, ModelFile file, long offset, CancellationToken cancellationToken)
        {
            Opened++;
            var stream = File.OpenRead(Path.Combine(folder, file.RemotePath ?? file.Path));
            stream.Position = offset;
            return ValueTask.FromResult(new ModelContent(stream, offset));
        }
    }

    /// <summary>A second process on the same folder.</summary>
    private sealed class OtherApp : IDisposable
    {
        private const string Name = "ContextIndex.Engine.Models.OtherApp";
        private readonly Process _process;

        private OtherApp(Process process) => _process = process;

        public static async Task<OtherApp> StartAsync(SharedFolderTests test, string command)
        {
            var tests = Path.Combine(PackageClosure.RepositoryRoot(), "tests");
            var output = Path.GetRelativePath(Path.Combine(tests, typeof(SharedFolderTests).Assembly.GetName().Name!), AppContext.BaseDirectory);
            var manifest = Path.Combine(test.Root, "manifest.json");
            await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(test.Model, ModelJson.Default.ModelManifest), Ct);
            // <root>/shared/Microsoft.NETCore.App/<version>/ belongs to <root>/dotnet.
            var host = Path.GetFullPath(Path.Combine(
                RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
            var other = new OtherApp(Process.Start(
                new ProcessStartInfo(host, ["exec", Path.Combine(tests, Name, output, Name + ".dll"), command, test.ModelsFolder, test.SourceFolder, manifest])
                {
                    RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true,
                })!);
            try
            {
                Assert.Equal("ready", await other.ReadAsync());
                return other;
            }
            catch
            {
                other.Dispose();
                throw;
            }
        }

        public void Continue() => _process.StandardInput.WriteLine();

        public Task<string?> ReadAsync() => _process.StandardOutput.ReadLineAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(60), Ct);

        public void Kill()
        {
            _process.Kill();
            _process.WaitForExit();
        }

        public void Dispose()
        {
            if (!_process.HasExited)
            {
                Kill();
            }
            _process.Dispose();
        }
    }
}
