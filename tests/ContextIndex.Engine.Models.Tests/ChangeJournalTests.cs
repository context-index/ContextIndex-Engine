// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Text.Json.Nodes;

namespace ContextIndex.Engine.Models.Tests;

/// <summary>
/// Files that are not read again because the change journal of NTFS says that they were not changed. The journal is made up, so these tests run
/// everywhere; the last ones read the real one.
/// </summary>
public sealed class ChangeJournalTests : ModelFixture
{
    private readonly TestDisk _disk = new() { Usn = 100 };

    private string WeightsFile => Path.Combine(Installed, "model.onnx");

    private string Record => Path.Combine(Installed, "model.json");

    private ModelInstallerOptions Trusting => Options() with { TrustChangeJournal = true };

    private async Task<ModelInstaller> InstalledAsync(ModelInstallerOptions options)
    {
        var installer = await OpenAsync(options, _disk);
        await installer.InstallAsync(Id, IModelSource.FromDirectory(SourceFolder), cancellationToken: Ct);
        return installer;
    }

    /// <summary>
    /// Gives the file wrong content and records the identity it then has, as if its times had been set back: the model opens only when the
    /// file is not read.
    /// </summary>
    private void DamageUnnoticed()
    {
        File.WriteAllBytes(WeightsFile, new byte[Weights.Length]);
        EditRecord(record => record["verified"]!["model.onnx"] = FileIdentity.Of(WeightsFile));
    }

    private void EditRecord(Action<JsonObject> edit)
    {
        var record = JsonNode.Parse(File.ReadAllText(Record))!.AsObject();
        edit(record);
        File.WriteAllText(Record, record.ToJsonString());
    }

    private long? RecordedUsn() => (long?)JsonNode.Parse(File.ReadAllText(Record))!["verifiedUsns"]?["model.onnx"];

    private static async Task<bool> OpensAsync(ModelInstaller installer)
    {
        try
        {
            using var lease = await installer.OpenModelAsync(Id, Ct);
            return lease is not null;
        }
        catch (ModelException exception) when (exception.ErrorCode == EngineMessageCodes.ModelFileCorrupt)
        {
            return false;
        }
    }

    [Theory]
    // The journal decides: the same number is trusted, another one or none is not.
    [InlineData(true, true, 100L, false)]
    [InlineData(true, true, 101L, true)]
    [InlineData(true, true, null, true)]
    // Without the option every file is read, whatever the journal says.
    [InlineData(true, false, 100L, true)]
    // The identity decides, and the journal can only add a doubt.
    [InlineData(false, false, 100L, false)]
    [InlineData(false, false, 101L, true)]
    [InlineData(false, false, null, false)]
    [InlineData(false, true, null, false)]
    public async Task The_number_of_the_last_change_says_whether_a_file_is_read(bool verify, bool trust, long? usn, bool isRead)
    {
        var installer = await InstalledAsync(Options() with { VerifyContentOnOpen = verify, TrustChangeJournal = trust });
        Assert.Equal(100, RecordedUsn());
        DamageUnnoticed();
        _disk.Usn = usn;

        Assert.Equal(!isRead, await OpensAsync(installer));
    }

    [Fact]
    public async Task The_same_number_does_not_vouch_for_a_file_with_another_identity()
    {
        var installer = await InstalledAsync(Trusting);
        File.Delete(WeightsFile);
        File.WriteAllBytes(WeightsFile, new byte[Weights.Length]);

        Assert.False(await OpensAsync(installer));
    }

    [Fact]
    public async Task A_file_without_a_recorded_number_is_read_once_and_then_remembered()
    {
        _disk.Usn = null;
        var installer = await InstalledAsync(Trusting);
        Assert.Null(RecordedUsn());
        _disk.Usn = 100;
        var intact = File.ReadAllBytes(WeightsFile);
        DamageUnnoticed();
        Assert.False(await OpensAsync(installer));
        Assert.Null(RecordedUsn());

        File.WriteAllBytes(WeightsFile, intact);
        Assert.True(await OpensAsync(installer));

        Assert.Equal(100, RecordedUsn());
        DamageUnnoticed();
        Assert.True(await OpensAsync(installer));
    }

    [Fact]
    public async Task A_file_trusted_by_its_identity_alone_gets_no_number_when_another_file_is_read()
    {
        _disk.Usn = null;
        var installer = await InstalledAsync(Options() with { VerifyContentOnOpen = false });
        DamageUnnoticed();
        _disk.Usn = 100;
        File.SetLastWriteTimeUtc(Path.Combine(Installed, "data", "tokenizer.json"), DateTime.UtcNow.AddMinutes(5));

        Assert.True(await OpensAsync(installer));

        Assert.Equal(100, (long?)JsonNode.Parse(File.ReadAllText(Record))!["verifiedUsns"]!["data/tokenizer.json"]);
        Assert.Null(RecordedUsn());
        Assert.False(await OpensAsync(await OpenAsync(Trusting, _disk)));
    }

    [Fact]
    public async Task A_changed_number_of_an_intact_file_is_recorded_after_the_file_was_read()
    {
        var installer = await InstalledAsync(Trusting);
        _disk.Usn = 250;

        Assert.True(await OpensAsync(installer));

        Assert.Equal(250, RecordedUsn());
    }

    [Fact]
    public async Task Without_a_journal_every_file_is_read_and_the_record_is_not_written_again()
    {
        _disk.Usn = null;
        var installer = await InstalledAsync(Trusting);
        var record = FileIdentity.Of(Record);

        Assert.True(await OpensAsync(installer));
        Assert.True(await OpensAsync(installer));
        Assert.Equal(record, FileIdentity.Of(Record));

        DamageUnnoticed();
        Assert.False(await OpensAsync(installer));
    }

    [Fact]
    public async Task An_explicit_check_reads_the_files_also_when_the_journal_is_trusted()
    {
        var installer = await InstalledAsync(Trusting);
        DamageUnnoticed();
        Assert.True(await OpensAsync(installer));

        Assert.False((await installer.VerifyAsync(Id, Ct))!.IsValid);
        Assert.Equal(ModelState.Corrupt, (await installer.GetStatusAsync(Id, verifyContent: true, Ct)).State);
    }

    [Fact]
    public async Task A_model_used_where_it_lies_has_its_numbers_in_the_record_of_the_installer()
    {
        var own = Path.Combine(Root, "own");
        var installer = await OpenAsync(Trusting with { ReferencesFolder = own }, _disk);
        await installer.AdoptInPlaceAsync(Model, SourceFolder, cancellationToken: Ct);
        var file = Path.Combine(SourceFolder, "model.onnx");
        var path = Path.Combine(own, Id + ".json");
        File.WriteAllBytes(file, new byte[Weights.Length]);
        var record = JsonNode.Parse(File.ReadAllText(path))!;
        record["verified"]!["model.onnx"] = FileIdentity.Of(file);
        File.WriteAllText(path, record.ToJsonString());

        Assert.True(await OpensAsync(installer));
        _disk.Usn = 101;
        Assert.False(await OpensAsync(installer));
    }

    [Theory]
    [InlineData(2, 64, 24, 4711L, 4711L)]
    [InlineData(3, 80, 40, 4711L, 4711L)]
    // No record of the file; a version that is not known; a record that is cut off.
    [InlineData(2, 64, 24, 0L, null)]
    [InlineData(3, 80, 40, 0L, null)]
    [InlineData(4, 80, 40, 4711L, null)]
    [InlineData(3, 47, 0, 4711L, null)]
    [InlineData(2, 31, 0, 4711L, null)]
    [InlineData(2, 6, null, 0L, null)]
    public void The_number_is_read_from_both_versions_of_the_record(int version, int length, int? at, long usn, long? expected)
    {
        // Every other byte is set, so that a number read at the wrong place is another one.
        var record = Enumerable.Repeat((byte)0x11, length).ToArray();
        if (at is { } offset)
        {
            BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(offset), usn);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), (ushort)version);

        Assert.Equal(expected, ChangeJournal.UsnIn(record));
    }

    [Fact]
    public void Another_system_has_no_number()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has the journal.");
        using var file = File.OpenHandle(Path.Combine(SourceFolder, "model.onnx"));
        Assert.Null(ChangeJournal.UsnOf(file));
    }

    [Fact]
    public async Task The_real_journal_notices_a_write_and_not_a_read()
    {
        var path = Path.Combine(SourceFolder, "model.onnx");
        var before = RealUsn(path);
        Assert.SkipWhen(before is null, "The drive of the temporary folder has no NTFS change journal.");
        await File.ReadAllBytesAsync(path, Ct);
        Assert.Equal(before, RealUsn(path));

        var written = File.GetLastWriteTimeUtc(path);
        await File.WriteAllBytesAsync(path, new byte[Weights.Length], Ct);
        File.SetLastWriteTimeUtc(path, written);

        Assert.True(RealUsn(path) > before);
    }

    [Fact]
    public async Task A_model_is_installed_opened_and_checked_with_the_real_journal()
    {
        Assert.SkipWhen(RealUsn(Path.Combine(SourceFolder, "model.onnx")) is null, "The drive of the temporary folder has no NTFS change journal.");
        var installer = await OpenAsync(Trusting);
        await installer.InstallAsync(Id, IModelSource.FromDirectory(SourceFolder), cancellationToken: Ct);
        Assert.NotNull(RecordedUsn());
        Assert.True(await OpensAsync(installer));
        Assert.Equal(RealUsn(WeightsFile), RecordedUsn());

        DamageUnnoticed();

        Assert.False(await OpensAsync(installer));
    }

    // Opened as the installer opens a file it checks: for asynchronous reading, and closed to writers.
    private static long? RealUsn(string path)
    {
        using var file = ModelFolderUse.Open(path);
        return ChangeJournal.UsnOf(file.SafeFileHandle);
    }
}
