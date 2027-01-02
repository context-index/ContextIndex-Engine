// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Models;

/// <summary>Options of <see cref="HuggingFaceClient"/>.</summary>
public sealed record HuggingFaceOptions
{
    /// <summary>Hugging Face or a mirror with the same paths. HTTPS, or HTTP on this computer.</summary>
    public Uri BaseAddress { get; init; } = new("https://huggingface.co/");

    /// <summary>
    /// Where <see cref="BaseAddress"/> may redirect to, over HTTPS only: exact host names, or <c>*.example.org</c> for the hosts below
    /// <c>example.org</c>.
    /// </summary>
    public IReadOnlyList<string> AllowedDownloadHosts { get; init; } = ["huggingface.co", "*.huggingface.co", "*.hf.co"];

    /// <summary>
    /// Returns the access token of the user, or null. Default: none. The token is sent to <see cref="BaseAddress"/> only, never to a
    /// host it redirects to, and it is in no message. When <see cref="BaseAddress"/> is a mirror (not <c>huggingface.co</c> or <c>hf.co</c>),
    /// it is not sent at all unless <see cref="SendAccessTokenToMirror"/> is true.
    /// </summary>
    public Func<CancellationToken, ValueTask<string?>>? GetAccessTokenAsync { get; init; }

    /// <summary>
    /// True: the token of <see cref="GetAccessTokenAsync"/> is also sent to a <see cref="BaseAddress"/> that is not Hugging Face. The operator
    /// of that mirror can then use the account of the user. Default: false.
    /// </summary>
    public bool SendAccessTokenToMirror { get; init; }

    /// <summary>
    /// How long one page of a file list, the data of a repository or a file of <see cref="HuggingFaceClient.ReadFileAsync"/> may take, from the
    /// request to its last byte. Default: 1 minute. Downloads have their own limit, <see cref="ModelInstallerOptions.StallTimeout"/>.
    /// </summary>
    public TimeSpan ListTimeout { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>A file of a repository.</summary>
/// <param name="Path">The path in the repository.</param>
/// <param name="SizeBytes">The size.</param>
/// <param name="Sha256">The SHA-256 of the content; null for small files, for which Hugging Face states none.</param>
public sealed record HuggingFaceFile(string Path, long SizeBytes, string? Sha256);

/// <summary>The first bytes of a file, from <see cref="HuggingFaceClient.ReadFileHeadAsync"/>.</summary>
/// <param name="Head">The bytes read, at most the count that was asked for.</param>
/// <param name="Length">The whole file's length: larger than <see cref="Head"/> when there was more to read.</param>
public sealed record HuggingFaceFileHead(byte[] Head, long Length);

/// <summary>The files of a repository at one commit.</summary>
/// <param name="Repository">The repository, <c>owner/name</c>.</param>
/// <param name="Revision">The commit, for <see cref="ModelManifest.Revision"/>.</param>
/// <param name="Files">The files.</param>
public sealed record HuggingFaceFileList(string Repository, string Revision, IReadOnlyList<HuggingFaceFile> Files);

/// <summary>What Hugging Face says about a repository. The owner of the repository wrote it; nobody checked it.</summary>
/// <param name="Id">The repository, <c>owner/name</c>, as Hugging Face names it now: a renamed one has another name than the request.</param>
/// <param name="Revision">The commit, for <see cref="ModelManifest.Revision"/>.</param>
/// <param name="Licence">
/// The id of the licence, for example <c>apache-2.0</c>, or <c>other</c>. Null: none is stated, or more than one. It is no licence text: read that
/// in the repository.
/// </param>
/// <param name="RequiresAccess">
/// The files need an account that the owner, or a form of the owner, has let in. It stays true when the access token already has access.
/// </param>
public sealed record HuggingFaceRepository(string Id, string Revision, string? Licence, bool RequiresAccess);

/// <summary>
/// Searches models, and lists and downloads files of Hugging Face repositories. As an <see cref="IModelSource"/> it delivers the files a
/// <see cref="ModelManifest"/> pins. It connects only when the host calls it.
/// </summary>
public sealed partial class HuggingFaceClient : IModelSource
{
    private const int MaxRedirects = 5;
    private const int MaxPages = 50;
    private const int MaxMetadataBytes = 8 * 1024 * 1024;
    private const string LicenceTag = "license:";

    private readonly HttpClient _http;
    private readonly HuggingFaceOptions _options;
    private readonly Uri _base;

    /// <summary>Creates a client.</summary>
    /// <param name="http">
    /// Sends the requests; the host owns it. Its handler should not follow redirects
    /// (<c>new SocketsHttpHandler { AllowAutoRedirect = false }</c>), so that every address is checked before it is contacted. With a
    /// handler that does, a forbidden address is refused only after the request.
    /// </param>
    /// <param name="options">The address, the allowed hosts and the access token.</param>
    public HuggingFaceClient(HttpClient http, HuggingFaceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        _http = http;
        _options = options ?? new HuggingFaceOptions();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_options.ListTimeout, TimeSpan.Zero, nameof(options));
        var address = _options.BaseAddress;
        if (!address.IsAbsoluteUri || address.UserInfo.Length > 0 || address.Query.Length > 0
            || !(address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback)))
        {
            throw new ArgumentException("The base address needs HTTPS (or HTTP on this computer) and no user name or query.", nameof(options));
        }
        if (http.DefaultRequestHeaders.Authorization is not null)
        {
            throw new ArgumentException("A default authorization would also be sent to other hosts; use GetAccessTokenAsync.", nameof(http));
        }
        _base = new Uri(address.AbsoluteUri.TrimEnd('/') + "/");
    }

    /// <inheritdoc/>
    public bool SupportsResume => true;

    /// <summary>Lists the files of a repository with the checksums Hugging Face states, at the commit a branch or tag points to now.</summary>
    /// <param name="repository">The repository, <c>owner/name</c>.</param>
    /// <param name="revision">A branch, a tag or a commit.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="ModelException">The repository does not exist, needs an account, or the server does not answer.</exception>
    public async ValueTask<HuggingFaceFileList> ListFilesAsync(
        string repository, string revision = "main", CancellationToken cancellationToken = default)
    {
        CheckRepository(repository, revision);
        var (info, _) = await GetJsonAsync(InfoAddress(repository, revision), cancellationToken);
        string commit;
        using (info)
        {
            commit = ReadCommit(info.RootElement);
        }
        var files = new List<HuggingFaceFile>();
        Uri? page = new(_base, $"api/models/{repository}/tree/{commit}?recursive=true");
        for (var pages = 0; page is not null; pages++)
        {
            if (pages == MaxPages)
            {
                throw Failed("too many files");
            }
            var (tree, next) = await GetJsonAsync(page, cancellationToken);
            using (tree)
            {
                if (tree.RootElement.ValueKind != JsonValueKind.Array)
                {
                    throw Failed("invalid answer");
                }
                files.AddRange(Read(() => tree.RootElement.EnumerateArray().Select(ReadFile).OfType<HuggingFaceFile>().ToList()));
            }
            page = next;
        }
        return new HuggingFaceFileList(repository, commit, files);
    }

    /// <summary>
    /// Says which commit a branch or tag points to now, which licence the repository states and whether its files need an account. It downloads
    /// no file, so an application can ask before it offers a model.
    /// </summary>
    /// <param name="repository">The repository, <c>owner/name</c>.</param>
    /// <param name="revision">A branch, a tag or a commit.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="ModelException">The repository does not exist, is private, or the server does not answer.</exception>
    public async Task<HuggingFaceRepository> GetRepositoryAsync(
        string repository, string revision = "main", CancellationToken cancellationToken = default)
    {
        CheckRepository(repository, revision);
        var (info, _) = await GetJsonAsync(InfoAddress(repository, revision), cancellationToken);
        using (info)
        {
            var root = info.RootElement;
            var commit = ReadCommit(root);
            return Read(() => new HuggingFaceRepository(
                Text(root, "id") is { } id && ManifestRules.IsValidRepository(id) ? id : repository, commit, ReadLicence(root), NeedsAccess(root)));
        }
    }

    /// <summary>
    /// Builds the manifest of a chat model from one file of a Hugging Face repository: a GGUF file of <see cref="ListFilesAsync"/>, stored with
    /// Git LFS (only such a file has the checksum a manifest is pinned by). The id is made from the repository, the file and the commit: a
    /// later commit of the same file gets another id, so that the new revision can be installed under its own id while the old one is still
    /// there, and not for another file of the same repository, such as another quantization. A repository without a
    /// stated licence gets one that needs <see cref="ModelInstallerOptions.AcceptLicenceAsync"/>, instead of failing.
    /// </summary>
    /// <param name="repository">The repository, <c>owner/name</c>.</param>
    /// <param name="commit">The commit the file comes from, 40 hexadecimal digits (<see cref="HuggingFaceFileList.Revision"/>).</param>
    /// <param name="file">The file, as <see cref="ListFilesAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the request for the licence.</param>
    /// <exception cref="ModelException">
    /// <paramref name="file"/> has no checksum, or the repository does not exist or the server does not answer (<see cref="GetRepositoryAsync"/>).
    /// </exception>
    public async Task<ModelManifest> CreateManifestAsync(string repository, string commit, HuggingFaceFile file, CancellationToken cancellationToken)
    {
        CheckRepository(repository, commit);
        ArgumentNullException.ThrowIfNull(file);
        if (!ManifestRules.IsCommit(commit))
        {
            throw new ArgumentException("A commit is 40 hexadecimal digits.", nameof(commit));
        }
        if (file.Sha256 is not { } sha256)
        {
            throw ModelException.InvalidManifest(
                $"'{file.Path}' has no checksum: only a file Hugging Face stores with Git LFS can be pinned");
        }
        var repositoryInfo = await GetRepositoryAsync(repository, commit, cancellationToken);
        return new ModelManifest
        {
            Id = SafeId(repository, commit, file.Path),
            DisplayName = repository,
            EngineFormat = ModelFormats.GgufChat,
            Licence = repositoryInfo.Licence is { } licence ? new ModelLicence(licence) : new ModelLicence("unknown") { RequiresAcceptance = true },
            Repository = repository,
            Revision = commit,
            Files = [new ModelFile(file.Path, sha256, file.SizeBytes)],
        };
    }

    /// <summary>
    /// Builds the manifest of an embedding model from an ONNX weight file of a Hugging Face repository (<see cref="ModelFormats.OnnxEmbedding"/>),
    /// the same way as <see cref="CreateManifestAsync(string, string, HuggingFaceFile, CancellationToken)"/> does for a chat model: the same
    /// checksum from Git LFS, the same handling of a repository without a stated licence, and an id from the same <see cref="SafeId"/>.
    /// <para>
    /// The small files beside the weights that the model also needs, for example <c>tokenizer.json</c> and <c>config.json</c>, have no checksum
    /// of their own: Hugging Face does not store such small files with Git LFS, so <see cref="ListFilesAsync"/> reports none for them. Each is
    /// read whole (<see cref="ReadFileAsync"/>) and hashed here instead, to be pinned the same way as the weights.
    /// </para>
    /// </summary>
    /// <param name="repository">The repository, <c>owner/name</c>.</param>
    /// <param name="commit">The commit the files come from, 40 hexadecimal digits (<see cref="HuggingFaceFileList.Revision"/>).</param>
    /// <param name="modelFile">The ONNX weight file, as <see cref="ListFilesAsync"/>.</param>
    /// <param name="smallFiles">The paths of the other files the model needs, for example <c>tokenizer.json</c>; at least one.</param>
    /// <param name="maxSmallFileBytes">The largest one of <paramref name="smallFiles"/> may be; a larger one fails without being read to its end.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <exception cref="ArgumentException"><paramref name="smallFiles"/> is empty.</exception>
    /// <exception cref="ModelException">
    /// <paramref name="modelFile"/> has no checksum, a file of <paramref name="smallFiles"/> does not exist, needs an account or is too large, or
    /// the repository does not exist or the server does not answer (<see cref="GetRepositoryAsync"/>).
    /// </exception>
    public async Task<ModelManifest> CreateManifestAsync(
        string repository, string commit, HuggingFaceFile modelFile, IReadOnlyList<string> smallFiles, int maxSmallFileBytes = 1024 * 1024,
        CancellationToken cancellationToken = default)
    {
        CheckRepository(repository, commit);
        ArgumentNullException.ThrowIfNull(modelFile);
        ArgumentNullException.ThrowIfNull(smallFiles);
        if (smallFiles.Count == 0)
        {
            throw new ArgumentException("An embedding model needs at least one small file besides its weights.", nameof(smallFiles));
        }
        if (!ManifestRules.IsCommit(commit))
        {
            throw new ArgumentException("A commit is 40 hexadecimal digits.", nameof(commit));
        }
        if (modelFile.Sha256 is not { } sha256)
        {
            throw ModelException.InvalidManifest(
                $"'{modelFile.Path}' has no checksum: only a file Hugging Face stores with Git LFS can be pinned");
        }
        var repositoryInfo = await GetRepositoryAsync(repository, commit, cancellationToken);
        var small = new List<ModelFile>();
        foreach (var path in smallFiles)
        {
            var content = await ReadFileAsync(repository, commit, path, maxSmallFileBytes, cancellationToken);
            small.Add(new ModelFile(path, Convert.ToHexString(SHA256.HashData(content)), content.LongLength));
        }
        return new ModelManifest
        {
            Id = SafeId(repository, commit, modelFile.Path),
            DisplayName = repository,
            EngineFormat = ModelFormats.OnnxEmbedding,
            Licence = repositoryInfo.Licence is { } licence ? new ModelLicence(licence) : new ModelLicence("unknown") { RequiresAcceptance = true },
            Repository = repository,
            Revision = commit,
            Files = [new ModelFile(modelFile.Path, sha256, modelFile.SizeBytes) { Role = ModelFileRoles.Model }, .. small],
        };
    }

    /// <summary>
    /// A valid id from a repository, a commit and one of its files: lower case, unsafe characters become <c>-</c>, at most 100 characters. The
    /// first 8 hexadecimal digits of the commit are appended for a person to read, and 16 more of a hash of the repository, the commit and
    /// the path for a file to be told apart by: two paths whose unsafe characters sanitize to the same text (for example <c>a!b.gguf</c> and
    /// <c>a-b.gguf</c>) would otherwise collide, and so would a sanitized name long enough to be cut to fit the 100 characters. The hash
    /// itself is never cut: it is computed from the inputs before they are sanitized or shortened, so it stays a different 16 digits for a
    /// different repository, commit or path even when the readable part in front of it is identical.
    /// </summary>
    private static string SafeId(string repository, string commit, string path)
    {
        var source = (repository + "-" + Path.GetFileNameWithoutExtension(path)).ToLowerInvariant();
        var id = new string([.. source.Select(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-' ? c : '-')]).Trim('-');
        id = id.Length > 0 && char.IsAsciiLetterOrDigit(id[0]) ? id : "m-" + id;
        var suffix = "-" + commit[..8].ToLowerInvariant() + "-" + Distinguisher(repository, commit, path);
        return (id.Length + suffix.Length <= 100 ? id : id[..(100 - suffix.Length)].TrimEnd('-')) + suffix;
    }

    /// <summary>16 hexadecimal digits of a hash of the whole repository, commit and path, never cut: see <see cref="SafeId"/>.</summary>
    private static string Distinguisher(string repository, string commit, string path) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(repository + "\u0000" + commit + "\u0000" + path)))[..16];

    /// <summary>
    /// Reads a small file into the memory, for example <c>config.json</c>, to find out before a download whether a model can work. There is no
    /// checksum to compare it with: treat the content as untrusted. Models are installed with <see cref="ModelInstaller"/>.
    /// </summary>
    /// <param name="repository">The repository, <c>owner/name</c>.</param>
    /// <param name="revision">
    /// A commit, a branch or a tag. Use the commit of <see cref="GetRepositoryAsync"/>, so that several files belong together.
    /// </param>
    /// <param name="path">The path in the repository, with <c>/</c> between its parts.</param>
    /// <param name="maxBytes">The largest content that is accepted; a larger file fails without being read to its end.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="ModelException">
    /// The file does not exist (<see cref="EngineMessageCodes.ModelFileMissing"/>), needs an account
    /// (<see cref="EngineMessageCodes.ModelDownloadDenied"/>), is too large, or the server does not answer
    /// (<see cref="EngineMessageCodes.ModelDownloadFailed"/>).
    /// </exception>
    public async Task<byte[]> ReadFileAsync(
        string repository, string revision, string path, int maxBytes, CancellationToken cancellationToken = default)
    {
        CheckRepository(repository, revision);
        if (!ManifestRules.IsValidPath(path))
        {
            throw new ArgumentException("A path is relative, has / between its parts and only names every platform allows.", nameof(path));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1);
        var (content, _) = await GetAsync(FileAddress(repository, revision, path), maxBytes, path, paged: false, cancellationToken);
        return content;
    }

    /// <summary>
    /// Reads the first bytes of a file, by a byte-range request: for facts a file's own header states near its start, before the rest
    /// (which can be gigabytes) is downloaded. For example, once an application also depends on the package of the engine format, a GGUF
    /// chat model's architecture, context window and layers with <c>ContextIndex.Engine.Chat.LlamaCpp.PartialGgufFacts.Read(head,
    /// length)</c>, passing it <see cref="HuggingFaceFileHead.Head"/> and <see cref="HuggingFaceFileHead.Length"/>.
    /// </summary>
    /// <param name="repository">The repository, <c>owner/name</c>.</param>
    /// <param name="revision">A commit, a branch or a tag.</param>
    /// <param name="path">The path in the repository, with <c>/</c> between its parts.</param>
    /// <param name="maxBytes">The most bytes to read, at least 1; a smaller file gives fewer.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="ModelException">
    /// The file does not exist (<see cref="EngineMessageCodes.ModelFileMissing"/>), needs an account
    /// (<see cref="EngineMessageCodes.ModelDownloadDenied"/>), or the server does not answer (<see cref="EngineMessageCodes.ModelDownloadFailed"/>).
    /// </exception>
    public async Task<HuggingFaceFileHead> ReadFileHeadAsync(
        string repository, string revision, string path, int maxBytes, CancellationToken cancellationToken = default)
    {
        CheckRepository(repository, revision);
        if (!ManifestRules.IsValidPath(path))
        {
            throw new ArgumentException("A path is relative, has / between its parts and only names every platform allows.", nameof(path));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1);
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(_options.ListTimeout);
        try
        {
            using var response = await SendAsync(FileAddress(repository, revision, path), 0, (long)maxBytes, time.Token);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new ModelException(EngineMessage.Create(EngineMessageCodes.ModelFileMissing, ("File", path)));
            }
            EnsureSuccess(response);
            var length = response.StatusCode == HttpStatusCode.PartialContent ? response.Content.Headers.ContentRange?.Length : null;
            using var content = new MemoryStream();
            await using var stream = await response.Content.ReadAsStreamAsync(time.Token);
            var buffer = new byte[64 * 1024];
            int read;
            while (content.Length < maxBytes
                && (read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, maxBytes - content.Length)), time.Token)) > 0)
            {
                content.Write(buffer, 0, read);
            }
            var bytes = content.ToArray();
            return new HuggingFaceFileHead(bytes, length ?? response.Content.Headers.ContentLength ?? bytes.Length);
        }
        catch (IOException exception)
        {
            throw Failed("connection lost", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failed("no answer in time", exception);
        }
    }

    /// <summary>Opens a file of a pinned model for downloading, from <paramref name="offset"/> on if the server can do that.</summary>
    /// <exception cref="ModelException">The server does not have the file, refuses it or does not answer.</exception>
    public async ValueTask<ModelContent> OpenAsync(ModelManifest model, ModelFile file, long offset, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ManifestRules.Check(model);
        if (model.Repository is null)
        {
            throw ModelException.InvalidManifest("it names no repository");
        }
        var address = FileAddress(model.Repository, model.Revision!, file.RemotePath ?? file.Path);
        var response = await SendAsync(address, offset, cancellationToken);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && offset > 0)
        {
            response.Dispose();
            response = await SendAsync(address, 0, cancellationToken);
        }
        try
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw ModelException.OfFile(EngineMessageCodes.ModelFileMissing, file);
            }
            EnsureSuccess(response);
            var start = 0L;
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = response.Content.Headers.ContentRange;
                if (range?.From != offset || (range.Length is { } length && length != file.SizeBytes))
                {
                    throw Failed("unexpected range");
                }
                start = offset;
            }
            if (response.Content.Headers.ContentLength is { } rest && rest > file.SizeBytes - start)
            {
                throw ModelException.OfFile(EngineMessageCodes.ModelFileCorrupt, file);
            }
            return new ModelContent(await response.Content.ReadAsStreamAsync(cancellationToken), start, response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static void CheckRepository(string repository, string revision)
    {
        if (!ManifestRules.IsValidRepository(repository))
        {
            throw new ArgumentException("A repository has the form owner/name.", nameof(repository));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(revision);
        // Escaping leaves dots as they are, and as a part of an address they would lead to another one. Git allows neither as a name.
        if (revision is "." or "..")
        {
            throw new ArgumentException("A revision is a branch, a tag or a commit.", nameof(revision));
        }
    }

    private Uri InfoAddress(string repository, string revision) =>
        new(_base, $"api/models/{repository}/revision/{Uri.EscapeDataString(revision)}");

    private Uri FileAddress(string repository, string revision, string path) =>
        new(_base, $"{repository}/resolve/{Uri.EscapeDataString(revision)}/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}");

    private async ValueTask<(JsonDocument Document, Uri? Next)> GetJsonAsync(Uri address, CancellationToken cancellationToken)
    {
        var (content, next) = await GetAsync(address, MaxMetadataBytes, null, paged: true, cancellationToken);
        return (Parse(content), next);
    }

    private static JsonDocument Parse(byte[] content)
    {
        try
        {
            return JsonDocument.Parse(content);
        }
        catch (JsonException exception)
        {
            throw Failed("invalid answer", exception);
        }
    }

    /// <summary>The whole answer to a request, and the address of the next page of a list.</summary>
    /// <param name="address">Where to ask.</param>
    /// <param name="maxBytes">A larger answer fails.</param>
    /// <param name="file">The path of the file that is asked for; null for data of the server.</param>
    /// <param name="paged">True: the address of the next page is read. A mirror may name the one of Hugging Face, which is refused.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    private async ValueTask<(byte[] Content, Uri? Next)> GetAsync(
        Uri address, int maxBytes, string? file, bool paged, CancellationToken cancellationToken)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(_options.ListTimeout);
        try
        {
            using var response = await SendAsync(address, 0, time.Token);
            if (file is not null && response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new ModelException(EngineMessage.Create(EngineMessageCodes.ModelFileMissing, ("File", file)));
            }
            EnsureSuccess(response);
            if (response.Content.Headers.ContentLength > maxBytes)
            {
                throw TooLarge();
            }
            using var content = new MemoryStream();
            await using var stream = await response.Content.ReadAsStreamAsync(time.Token);
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, time.Token)) > 0)
            {
                if (content.Length + read > maxBytes)
                {
                    throw TooLarge();
                }
                content.Write(buffer, 0, read);
            }
            return (content.ToArray(), paged ? NextPage(response, address) : null);
        }
        catch (IOException exception)
        {
            throw Failed("connection lost", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failed("no answer in time", exception);
        }

        ModelException TooLarge() => Failed(file is null ? "answer too large" : "file too large");
    }

    /// <summary>Sends a GET request and follows redirects to allowed addresses. The token goes to the base address only.</summary>
    private ValueTask<HttpResponseMessage> SendAsync(Uri first, long offset, CancellationToken cancellationToken) =>
        SendAsync(first, offset, null, cancellationToken);

    /// <summary>As the other overload, with a byte range that also has an end (<paramref name="maxBytes"/> from <paramref name="offset"/>).</summary>
    private async ValueTask<HttpResponseMessage> SendAsync(Uri first, long offset, long? maxBytes, CancellationToken cancellationToken)
    {
        var address = first;
        for (var redirects = 0; redirects <= MaxRedirects; redirects++)
        {
            EnsureAllowed(address);
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("ContextIndex-Engine");
            // A compressed answer would have other lengths and ranges than the file.
            request.Headers.AcceptEncoding.ParseAdd("identity");
            if (offset > 0 || maxBytes is not null)
            {
                request.Headers.Range = new RangeHeaderValue(offset, maxBytes is { } max ? offset + max - 1 : null);
            }
            if (IsBase(address) && MayReceiveToken && _options.GetAccessTokenAsync is { } getToken
                && await getToken(cancellationToken) is { Length: > 0 } token)
            {
                // Checked here, because the error text of the header class would contain the token.
                request.Headers.Authorization = token.All(c => c is > ' ' and <= '~')
                    ? new AuthenticationHeaderValue("Bearer", token)
                    : throw new InvalidOperationException("The access token contains characters that are not allowed.");
            }
            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }
            catch (HttpRequestException exception)
            {
                throw Failed("no connection", exception);
            }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                throw Failed("no answer in time", exception);
            }
            try
            {
                // Differs when the handler of the host followed redirects itself.
                EnsureAllowed(response.RequestMessage?.RequestUri ?? address);
                if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                {
                    return response;
                }
                address = response.Headers.Location is { } location && Uri.TryCreate(address, location, out var next)
                    ? next
                    : throw Failed("redirect without an address");
            }
            catch
            {
                response.Dispose();
                throw;
            }
            response.Dispose();
        }
        throw Failed("too many redirects");
    }

    private void EnsureAllowed(Uri address)
    {
        if (!IsBase(address)
            && !(address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0
                && _options.AllowedDownloadHosts.Any(allowed => Covers(allowed, address.IdnHost))))
        {
            throw new ModelException(EngineMessage.Create(EngineMessageCodes.ModelDownloadHostRefused, ("Host", address.IdnHost)));
        }
    }

    private bool MayReceiveToken => _options.SendAccessTokenToMirror
        || (_base.Scheme == Uri.UriSchemeHttps && _base.IsDefaultPort && _base.IdnHost is "huggingface.co" or "hf.co");

    private bool IsBase(Uri address) =>
        address.UserInfo.Length == 0
        && Uri.Compare(address, _base, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;

    private static bool Covers(string allowed, string host) => allowed.StartsWith("*.", StringComparison.Ordinal)
        ? host.Length > allowed.Length - 1 && host.EndsWith(allowed[1..], StringComparison.OrdinalIgnoreCase)
        : string.Equals(host, allowed, StringComparison.OrdinalIgnoreCase);

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new ModelException(new EngineMessage(EngineMessageCodes.ModelDownloadDenied));
        }
        if (!response.IsSuccessStatusCode)
        {
            throw Failed("HTTP " + (int)response.StatusCode);
        }
    }

    private static ModelException Failed(string reason, Exception? innerException = null) =>
        new(EngineMessage.Create(EngineMessageCodes.ModelDownloadFailed, ("Reason", reason)), innerException);

    private Uri? NextPage(HttpResponseMessage response, Uri address)
    {
        if (!response.Headers.TryGetValues("Link", out var links))
        {
            return null;
        }
        var match = NextLink().Match(string.Join(", ", links));
        if (!match.Success)
        {
            return null;
        }
        return Uri.TryCreate(address, match.Groups[1].Value, out var next) && IsBase(next) ? next : throw Failed("invalid answer");
    }

    /// <summary>A file of the listing; null for a folder and for a path that cannot be stored on every platform.</summary>
    private static HuggingFaceFile? ReadFile(JsonElement entry)
    {
        if (Text(entry, "type") != "file" || Text(entry, "path") is not { } path || !ManifestRules.IsValidPath(path)
            || !entry.TryGetProperty("size", out var sizeValue) || sizeValue.ValueKind != JsonValueKind.Number || !sizeValue.TryGetInt64(out var size))
        {
            return null;
        }
        var checksum = entry.TryGetProperty("lfs", out var lfs) ? Text(lfs, "oid") : null;
        return new HuggingFaceFile(path, size, ManifestRules.IsSha256(checksum) ? checksum : null);
    }

    private static string ReadCommit(JsonElement info) =>
        Read(() => Text(info, "sha")) is { } sha && ManifestRules.IsCommit(sha) ? sha : throw Failed("invalid answer");

    /// <summary>The licence of the model card, or of the tags Hugging Face makes from it; null when it is not exactly one plain id.</summary>
    private static string? ReadLicence(JsonElement info)
    {
        var licences = info.TryGetProperty("cardData", out var card) && card.ValueKind == JsonValueKind.Object
            && card.TryGetProperty("license", out var stated) ? Texts(stated) : [];
        if (licences.Length == 0 && info.TryGetProperty("tags", out var tags))
        {
            licences = [.. Texts(tags).Where(tag => tag.StartsWith(LicenceTag, StringComparison.Ordinal)).Select(tag => tag[LicenceTag.Length..])];
        }
        return licences is [var licence] && LicenceId().IsMatch(licence) ? licence : null;
    }

    /// <summary>False only when the server says so, or nothing: a new kind of restriction counts as one.</summary>
    private static bool NeedsAccess(JsonElement info) =>
        IsRestricted(info, "gated") || IsRestricted(info, "private");

    private static bool IsRestricted(JsonElement info, string name) =>
        info.TryGetProperty(name, out var value) && value.ValueKind is not (JsonValueKind.False or JsonValueKind.Null);

    /// <summary>A text, or the texts of a list.</summary>
    private static string[] Texts(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => [value.GetString()!],
        JsonValueKind.Array => [.. value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)],
        _ => [],
    };

    /// <summary>Text that is no valid Unicode is noticed only when it is read.</summary>
    private static T Read<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (InvalidOperationException exception)
        {
            throw Failed("invalid answer", exception);
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    [GeneratedRegex("<([^<>]+)>; *rel=\"?next\"?", RegexOptions.CultureInvariant)]
    private static partial Regex NextLink();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+-]{0,99}\z", RegexOptions.CultureInvariant)]
    private static partial Regex LicenceId();
}
