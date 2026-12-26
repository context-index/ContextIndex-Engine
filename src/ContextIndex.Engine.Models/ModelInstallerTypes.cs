// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Models;

/// <summary>Options of <see cref="ModelInstaller"/>.</summary>
public sealed record ModelInstallerOptions
{
    /// <summary>The folder of the installed models. The installer writes nowhere else.</summary>
    public required string ModelsFolder { get; init; }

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
    /// False: <see cref="ModelInstaller.OpenModelAsync"/> does not compute the checksum of a file that was not written since it was verified
    /// (its time of writing is not later than that of the record in <c>model.json</c>); only its size is compared. A newer file is still read.
    /// This saves reading gigabytes on every load, but a change that keeps the size and sets an old time is not noticed: leave it true when
    /// somebody else can write into the models folder. Default: true.
    /// </summary>
    public bool VerifyContentOnOpen { get; init; } = true;

    /// <summary>The clock.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>How long an installation waits for applications that use the model; replaced in tests.</summary>
    internal TimeSpan InUseTimeout { get; init; } = TimeSpan.FromSeconds(30);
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
}

/// <summary>A model in the models folder (<see cref="ModelInstaller.ListModelsAsync"/>).</summary>
/// <param name="Model">What its record says it is.</param>
/// <param name="Folder">The folder with its files.</param>
public sealed record InstalledModelEntry(ModelManifest Model, string Folder)
{
    /// <summary>The application that installed the files; null when it is not known.</summary>
    public string? InstalledBy { get; init; }

    /// <summary>The files were copied into the folder by hand or by another program, found complete and taken over; no installer put them there.</summary>
    public bool Adopted { get; init; }
}

/// <summary>A download that did not finish (<see cref="ModelInstaller.ListPartialDownloadsAsync"/>).</summary>
/// <param name="ModelId">The model.</param>
/// <param name="DownloadedBytes">The bytes on the disk.</param>
/// <param name="LastWritten">When the last of them arrived.</param>
public sealed record PartialModelDownload(string ModelId, long DownloadedBytes, DateTimeOffset LastWritten)
{
    /// <summary>The size of the model; null when the catalog does not have it.</summary>
    public long? TotalBytes { get; init; }

    /// <summary>An installation of the model runs now, in this or another process.</summary>
    public bool IsInstalling { get; init; }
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
