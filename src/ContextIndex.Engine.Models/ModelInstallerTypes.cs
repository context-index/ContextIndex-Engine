// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Models;

/// <summary>Options of <see cref="ModelInstaller"/>.</summary>
public sealed record ModelInstallerOptions
{
    /// <summary>The folder of the installed models. The installer writes nowhere else.</summary>
    public required string ModelsFolder { get; init; }

    /// <summary>
    /// Where partial downloads are kept, one folder per model in it. Installations that share the models folder give each their own, so
    /// that they do not continue or discard each other's. It must not be the models folder or one above it, and below it its name must
    /// start with a dot. On another drive the finished files are copied. Default: <c>.engine-downloads</c> in the models folder.
    /// </summary>
    public string? PartialDownloadsFolder { get; init; }

    /// <summary>
    /// Where the records of models that are used where they lie are kept (<see cref="ModelInstaller.AdoptInPlaceAsync"/>). Set it when the
    /// models folder is shared and each application has its own list, with the same rules as <see cref="PartialDownloadsFolder"/>.
    /// Default: <c>.engine-references</c> in the models folder.
    /// </summary>
    public string? ReferencesFolder { get; init; }

    /// <summary>
    /// The name of the host in the record of a model it installs: 1 to 64 letters, digits, spaces, <c>.</c>, <c>_</c> and <c>-</c>. Set it when
    /// other applications use the folder too, so that one does not take the version another one installed for its own. Default: none.
    /// </summary>
    public string? Application { get; init; }

    /// <summary>
    /// Asks the user whether files this application did not install may be deleted, because a model takes their place or
    /// <see cref="ModelInstaller.RemoveAsync"/> removes it. It is called before anything is transferred or deleted. If the files change until then, the installation fails. Default: none, then nothing of others is replaced
    /// (<see cref="EngineMessageCodes.ModelFolderHasOtherFiles"/>).
    /// </summary>
    public Func<ModelReplacement, CancellationToken, ValueTask<bool>>? ConfirmReplaceAsync { get; init; }

    /// <summary>The models that can be installed by id.</summary>
    public IModelCatalog Catalog { get; init; } = ModelCatalog.BuiltIn;

    /// <summary>The model <see cref="ModelInstaller.GetSearchModelStatusAsync"/> reports on.</summary>
    public string SearchModelId { get; init; } = ModelCatalog.DefaultSearchModelId;

    /// <summary>The engine formats the host can run. A model of another format is not installed.</summary>
    public IReadOnlyList<string> SupportedEngineFormats { get; init; } = [ModelFormats.OnnxEmbedding];

    /// <summary>
    /// Asks the user to accept the licence of a model (<see cref="ModelLicence.RequiresAcceptance"/>). It is called before anything is
    /// transferred. Default: none, then such a model is not installed.
    /// </summary>
    public Func<ModelManifest, CancellationToken, ValueTask<bool>>? AcceptLicenceAsync { get; init; }

    /// <summary>Receives one <see cref="ModelInstallFinished"/> per installation.</summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>Space that must stay free on the disk after an installation. Default: 512 MiB.</summary>
    public long FreeSpaceReserveBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>A transfer that delivers nothing for this long has failed. Default: one minute.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>A partial download that was not continued for this long is removed at the next start. Default: 7 days.</summary>
    public TimeSpan PartialDownloadLifetime { get; init; } = TimeSpan.FromDays(7);

    /// <summary>
    /// False: <see cref="ModelInstaller.OpenModelAsync"/> trusts a file without reading it when it is the one that was verified: the same
    /// volume and file id (Windows) or device and inode (Linux, macOS), size, time of writing and change time as recorded then. Anything
    /// else is read and compared again, also a file on a system that does not tell these values. So a replaced file and a file written in
    /// place are noticed, also when its time of writing was set back. This is no protection against somebody who attacks: who can write into
    /// the folder can also change the record, or set the change time of NTFS with system calls. Leave it true when somebody untrusted can
    /// write there. Where NTFS has a change journal, the number of the last change of the file must be the recorded one too. Default: true.
    /// </summary>
    public bool VerifyContentOnOpen { get; init; } = true;

    /// <summary>
    /// True: on Windows, <see cref="ModelInstaller.OpenModelAsync"/> trusts a file without reading it when the change journal of NTFS says that
    /// it was not changed since its checksum was last compared: the number of its last change (USN) is the recorded one, and so is all that
    /// <see cref="VerifyContentOnOpen"/> names. Every other file is read and compared, and then recorded: one seen for the first time or changed
    /// since, every file on a drive without NTFS or without a journal, and every file on Linux and macOS.
    /// <see cref="ModelInstaller.VerifyAsync"/> and <see cref="ModelInstaller.GetStatusAsync"/> with <c>verifyContent</c> always read the files.
    /// The recorded numbers are in <c>model.json</c>, so this too is no protection against somebody who can write into the folder. Without
    /// effect when <see cref="VerifyContentOnOpen"/> is false. Default: false.
    /// </summary>
    public bool TrustChangeJournal { get; init; }

    /// <summary>The clock.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>
    /// How long <see cref="ModelInstaller.RemoveAsync"/> and an installation that replaces a model wait for applications that use it
    /// before they fail with <see cref="EngineMessageCodes.ModelInUse"/>. Lower it to fail sooner than the default; a cancellation token
    /// also ends the wait early, with <see cref="OperationCanceledException"/> instead. Default: 30 seconds.
    /// </summary>
    public TimeSpan InUseTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>What an installation would delete (<see cref="ModelInstallerOptions.ConfirmReplaceAsync"/>).</summary>
/// <param name="Model">The model that is installed.</param>
/// <param name="Files">The files in its folder that would be deleted, relative with <c>/</c>.</param>
/// <param name="InstalledBy">The application that installed the model there; null when it is not known.</param>
public sealed record ModelReplacement(ModelManifest Model, IReadOnlyList<string> Files, string? InstalledBy);

/// <summary>Whether a model can be used.</summary>
public enum ModelState
{
    /// <summary>Installed and ready.</summary>
    Usable,

    /// <summary>Not installed, or installed with other files than the catalog pins now.</summary>
    Missing,

    /// <summary>A file is missing or changed. Installing again repairs it.</summary>
    Corrupt,

    /// <summary>The model needs an engine format this version does not have (<see cref="ModelStatus.EngineFormat"/>).</summary>
    Incompatible,

    /// <summary>Installed, but the acceptance of its licence is not recorded. Installing again asks for it and transfers nothing.</summary>
    NeedsLicenceAcceptance,
}

/// <summary>The state of a model.</summary>
/// <param name="ModelId">The model.</param>
/// <param name="State">Whether it can be used.</param>
public sealed record ModelStatus(string ModelId, ModelState State)
{
    /// <summary>The engine format the model needs; null when the model is unknown.</summary>
    public string? EngineFormat { get; init; }

    /// <summary>The folder with the files; null unless the model is <see cref="ModelState.Usable"/>.</summary>
    public string? Folder { get; init; }

    // Carries the answer about the licence over the check of the files; false in every status that is returned.
    internal bool NeedsLicence { get; init; }
}

/// <summary>A model in the models folder (<see cref="ModelInstaller.ListModelsAsync(CancellationToken)"/>).</summary>
/// <param name="Model">What its record says it is.</param>
/// <param name="Folder">The folder with its files.</param>
public sealed record InstalledModelEntry(ModelManifest Model, string Folder)
{
    /// <summary>The application that installed the files; null when it is not known.</summary>
    public string? InstalledBy { get; init; }

    /// <summary>The files were copied into the folder by hand or by another program, found complete and taken over; no installer put them there.</summary>
    public bool Adopted { get; init; }

    /// <summary>The files lie outside of the control of the installer (<see cref="ModelInstaller.AdoptInPlaceAsync"/>); it never changes them.</summary>
    public bool IsReference { get; init; }
}

/// <summary>What <see cref="ModelInstaller.ListModelsAsync(bool, CancellationToken)"/> found.</summary>
/// <param name="Models">As <see cref="ModelInstaller.ListModelsAsync(CancellationToken)"/>.</param>
/// <param name="UnreadableIds">
/// The id of a model whose record exists but could not be read just now, for example because another program has it open or is writing it
/// right then, sorted; empty when every record could be read. It does not mean the record is damaged: ask again later.
/// </param>
public sealed record ModelListing(IReadOnlyList<InstalledModelEntry> Models, IReadOnlyList<string> UnreadableIds);

/// <summary>A download that did not finish (<see cref="ModelInstaller.ListPartialDownloadsAsync"/>).</summary>
/// <param name="ModelId">The model.</param>
/// <param name="DownloadedBytes">The bytes on the disk.</param>
/// <param name="LastWritten">When the last of them arrived.</param>
public sealed record PartialModelDownload(string ModelId, long DownloadedBytes, DateTimeOffset LastWritten)
{
    /// <summary>The size of the model; null when nothing says what was downloaded.</summary>
    public long? TotalBytes { get; init; }

    /// <summary>
    /// What was downloaded, with its repository, commit, files and checksums, for <see cref="ModelInstaller.InstallManifestAsync"/>; null
    /// only for a download of an earlier version of a model the catalog does not have.
    /// </summary>
    public ModelManifest? Manifest { get; init; }

    /// <summary>The files of <see cref="Manifest"/> and how much of each is there; empty without a manifest.</summary>
    public IReadOnlyList<PartialModelFile> Files { get; init; } = [];

    /// <summary>An installation of the model runs now, in this or another process.</summary>
    public bool IsInstalling { get; init; }
}

/// <summary>A file of a partial download.</summary>
/// <param name="Path">The path in the folder of the model (<see cref="ModelFile.Path"/>).</param>
/// <param name="Sha256">The expected SHA-256 of the complete file.</param>
/// <param name="SizeBytes">The size of the complete file.</param>
/// <param name="DownloadedBytes">The bytes in the download folder; 0 when it has not started or is installed already.</param>
public sealed record PartialModelFile(string Path, string Sha256, long SizeBytes, long DownloadedBytes);

/// <summary>What <see cref="ModelInstaller.ImportPartialDownloadAsync"/> did.</summary>
public enum PartialImportResult
{
    /// <summary>The next installation continues from it.</summary>
    Imported,

    /// <summary>A partial download with at least as many bytes is there already.</summary>
    KeptExisting,

    /// <summary>It belongs to another version of the file: the installation downloads it from the start.</summary>
    OtherVersion,

    /// <summary>It is missing, empty, too long, or complete with another checksum.</summary>
    Unusable,
}

/// <summary>A folder with model files and no record (<see cref="ModelInstaller.ListUnrecordedModelsAsync"/>).</summary>
/// <param name="Name">The name of the folder as it is on the disk.</param>
/// <param name="Folder">The full path.</param>
/// <param name="ModelFiles">The GGUF and ONNX files in it, relative with <c>/</c>.</param>
public sealed record UnrecordedModelFolder(string Name, string Folder, IReadOnlyList<string> ModelFiles)
{
    /// <summary>The name in lower case, when that is a valid model id.</summary>
    public string? ModelId { get; init; }

    /// <summary>The model of the catalog with this id. Whether the files are its files says <see cref="ModelInstaller.VerifyAsync"/>.</summary>
    public ModelManifest? CatalogModel { get; init; }
}

/// <summary>One file as <see cref="ModelInstaller.VerifyAsync"/> found it.</summary>
/// <param name="Path">The path in the folder of the model.</param>
/// <param name="ExpectedSha256">The checksum of the catalog or the record.</param>
/// <param name="ActualSha256">The checksum of the file, in lower case; null when it is missing.</param>
/// <param name="SizeBytes">The size of the file; null when it is missing.</param>
public sealed record VerifiedModelFile(string Path, string ExpectedSha256, string? ActualSha256, long? SizeBytes)
{
    /// <summary>The size the file should have.</summary>
    public long ExpectedSizeBytes { get; init; }

    /// <summary>The file is there with this size and checksum.</summary>
    public bool IsValid => SizeBytes == ExpectedSizeBytes && string.Equals(ActualSha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Whether <see cref="ModelInstaller.VerifyAsync"/> found the model to be trustworthy.</summary>
public enum ModelVerificationState
{
    /// <summary>Every file of the manifest is there with its size and checksum, and nothing else in the folder is unpinned.</summary>
    Valid,

    /// <summary>A file of the manifest is missing, or its size or checksum does not match.</summary>
    Invalid,

    /// <summary>
    /// Every file of the manifest matches, but the folder also has a file that nothing pins (<see cref="ModelVerification.UnpinnedFiles"/>):
    /// no checksum in the manifest or the record says what it should be, so a host that loads it cannot be told it is the right one.
    /// </summary>
    Unknown,
}

/// <summary>What <see cref="ModelInstaller.VerifyAsync"/> found.</summary>
/// <param name="Model">The manifest the files were compared with: the catalog's, when the id is one of its models, never a record's.</param>
/// <param name="Folder">The folder that was read.</param>
/// <param name="Files">Every file of the manifest.</param>
public sealed record ModelVerification(ModelManifest Model, string Folder, IReadOnlyList<VerifiedModelFile> Files)
{
    /// <summary>
    /// Files in the folder that a host loads beside the model but that <see cref="Model"/> does not pin, for example a projector dropped
    /// in by hand without a manifest of its own; relative with <c>/</c>, as <see cref="VerifiedModelFile.Path"/>. They were not read.
    /// </summary>
    public IReadOnlyList<string> UnpinnedFiles { get; init; } = [];

    /// <summary>Whether the model can be used as is, needs a repair, or cannot be judged because of <see cref="UnpinnedFiles"/>.</summary>
    public ModelVerificationState State =>
        !Files.All(file => file.IsValid) ? ModelVerificationState.Invalid
        : UnpinnedFiles.Count > 0 ? ModelVerificationState.Unknown
        : ModelVerificationState.Valid;

    /// <summary>Every file is there with its size and checksum, and nothing is unpinned.</summary>
    public bool IsValid => State == ModelVerificationState.Valid;
}

/// <summary>What a file is (<see cref="ModelInstaller.IdentifyFileAsync(string, System.Threading.CancellationToken, System.IProgress{double}?)"/>).</summary>
/// <param name="Sha256">Its checksum, in lower case.</param>
/// <param name="SizeBytes">Its size.</param>
public sealed record ModelFileIdentification(string Sha256, long SizeBytes)
{
    /// <summary>The first model of the catalog with a file of this content; null: none.</summary>
    public ModelManifest? Model { get; init; }

    /// <summary>That file of <see cref="Model"/>.</summary>
    public ModelFile? File { get; init; }
}

/// <summary>An installed model.</summary>
/// <param name="Model">The model.</param>
/// <param name="Folder">The folder with its files.</param>
/// <param name="AlreadyInstalled">True when it was complete before and nothing was changed.</param>
public sealed record ModelInstallResult(ModelManifest Model, string Folder, bool AlreadyInstalled);

/// <summary>What an installation is doing.</summary>
public enum ModelInstallStep
{
    /// <summary>Checks the files that are there already.</summary>
    Checking,

    /// <summary>Downloads or copies files and computes their checksums.</summary>
    Transferring,

    /// <summary>The model is installed.</summary>
    Finished,
}

/// <summary>How far an installation is. Reported about every half percent.</summary>
/// <param name="ModelId">The model.</param>
/// <param name="Step">What is being done.</param>
/// <param name="DoneBytes">Bytes done in this step. It falls when a server cannot continue a partial download.</param>
/// <param name="TotalBytes">The size of the model.</param>
public sealed record ModelInstallProgress(string ModelId, ModelInstallStep Step, long DoneBytes, long TotalBytes);

/// <summary>How an installation ended.</summary>
public enum ModelInstallOutcome
{
    /// <summary>The model is installed.</summary>
    Installed,

    /// <summary>It failed (<see cref="ModelInstallFinished.ErrorCode"/>).</summary>
    Failed,

    /// <summary>It was cancelled.</summary>
    Cancelled,
}

/// <summary>
/// An installation ended. One event per installation; none when the model was already complete. Contains no path and no address.
/// </summary>
/// <param name="ModelId">The model.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="Duration">The time of the transfer, without waiting for another installation or for the user.</param>
/// <param name="TransferredBytes">Bytes read from the source.</param>
public sealed record ModelInstallFinished(string ModelId, ModelInstallOutcome Outcome, TimeSpan Duration, long TransferredBytes) : EngineEvent
{
    /// <summary>The error code of a failed installation (<see cref="EngineMessageCodes"/>); null when the error has none.</summary>
    public string? ErrorCode { get; init; }
}
