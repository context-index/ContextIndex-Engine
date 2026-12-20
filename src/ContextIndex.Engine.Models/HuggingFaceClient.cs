// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;
using System.Net.Http.Headers;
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
    /// host it redirects to, and it is in no message.
    /// </summary>
    public Func<CancellationToken, ValueTask<string?>>? GetAccessTokenAsync { get; init; }

    /// <summary>
    /// How long one page of a file list may take, from the request to its last byte. Default: 1 minute. Downloads have their own limit,
    /// <see cref="ModelInstallerOptions.StallTimeout"/>.
    /// </summary>
    public TimeSpan ListTimeout { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>A file of a repository.</summary>
/// <param name="Path">The path in the repository.</param>
/// <param name="SizeBytes">The size.</param>
/// <param name="Sha256">The SHA-256 of the content; null for small files, for which Hugging Face states none.</param>
public sealed record HuggingFaceFile(string Path, long SizeBytes, string? Sha256);

/// <summary>The files of a repository at one commit.</summary>
/// <param name="Repository">The repository, <c>owner/name</c>.</param>
/// <param name="Revision">The commit, for <see cref="ModelManifest.Revision"/>.</param>
/// <param name="Files">The files.</param>
public sealed record HuggingFaceFileList(string Repository, string Revision, IReadOnlyList<HuggingFaceFile> Files);

/// <summary>
/// Lists and downloads files of Hugging Face repositories. As an <see cref="IModelSource"/> it delivers the files a
/// <see cref="ModelManifest"/> pins. It connects only when the host calls it.
/// </summary>
public sealed partial class HuggingFaceClient : IModelSource
{
    private const int MaxRedirects = 5;
    private const int MaxPages = 50;
    private const int MaxMetadataBytes = 8 * 1024 * 1024;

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
        if (!ManifestRules.IsValidRepository(repository))
        {
            throw new ArgumentException("A repository has the form owner/name.", nameof(repository));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(revision);
        var (info, _) = await GetJsonAsync(
            new Uri(_base, $"api/models/{repository}/revision/{Uri.EscapeDataString(revision)}"), cancellationToken);
        string commit;
        using (info)
        {
            commit = Read(() => Text(info.RootElement, "sha")) is { } sha && ManifestRules.IsCommit(sha) ? sha : throw Failed("invalid answer");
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
        var path = string.Join('/', (file.RemotePath ?? file.Path).Split('/').Select(Uri.EscapeDataString));
        var address = new Uri(_base, $"{model.Repository}/resolve/{model.Revision}/{path}");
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

    private async ValueTask<(JsonDocument Document, Uri? Next)> GetJsonAsync(Uri address, CancellationToken cancellationToken)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(_options.ListTimeout);
        try
        {
            using var response = await SendAsync(address, 0, time.Token);
            EnsureSuccess(response);
            using var content = new MemoryStream();
            await using var stream = await response.Content.ReadAsStreamAsync(time.Token);
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, time.Token)) > 0)
            {
                if (content.Length + read > MaxMetadataBytes)
                {
                    throw Failed("answer too large");
                }
                content.Write(buffer, 0, read);
            }
            return (JsonDocument.Parse(content.ToArray()), NextPage(response, address));
        }
        catch (JsonException exception)
        {
            throw Failed("invalid answer", exception);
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

    /// <summary>Sends a GET request and follows redirects to allowed addresses. The token goes to the base address only.</summary>
    private async ValueTask<HttpResponseMessage> SendAsync(Uri first, long offset, CancellationToken cancellationToken)
    {
        var address = first;
        for (var redirects = 0; redirects <= MaxRedirects; redirects++)
        {
            EnsureAllowed(address);
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("ContextIndex-Engine");
            // A compressed answer would have other lengths and ranges than the file.
            request.Headers.AcceptEncoding.ParseAdd("identity");
            if (offset > 0)
            {
                request.Headers.Range = new RangeHeaderValue(offset, null);
            }
            if (IsBase(address) && _options.GetAccessTokenAsync is { } getToken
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
}
