// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// Reads the NuGet package of DirectML. Only two files with names that are fixed here are written, under names that are fixed here; no name of
/// the package is used as a path.
/// </summary>
internal static class DirectMlPackage
{
    internal const string LicenceFileName = "DirectML-LICENSE.txt";

    private const string LicenceEntry = "LICENSE.txt";

    /// <summary>The largest sizes in bytes. Version 1.15.4 has 202 MB, 18.5 MB and 10 KB.</summary>
    internal sealed record Limits(long Package, long Library, long Licence)
    {
        public static Limits Default { get; } = new(512L << 20, 128L << 20, 1L << 20);
    }

    internal static async Task<string> ExtractAsync(
        Stream package, string sha512, string targetFolder, Architecture processor, Limits limits, CancellationToken cancellationToken)
    {
        var expected = ParseHash(sha512);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFolder);
        if (!Path.IsPathFullyQualified(targetFolder))
        {
            throw new ArgumentException("A full path is needed.", nameof(targetFolder));
        }
        var platform = processor switch
        {
            Architecture.X64 => "x64-win",
            Architecture.Arm64 => "arm64-win",
            Architecture.X86 => "x86-win",
            _ => throw new PlatformNotSupportedException("There is no DirectML for this processor."),
        };
        var folder = Path.GetFullPath(targetFolder);
        Directory.CreateDirectory(folder);

        // A copy nobody else can open: what is unpacked is what was compared.
        await using var copy = new FileStream(TemporaryName(folder), new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None, Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose,
        });
        if (!CryptographicOperations.FixedTimeEquals(await CopyAsync(package, copy, limits.Package, cancellationToken), expected))
        {
            throw new InvalidDataException("The package has another checksum than expected.");
        }
        copy.Position = 0;
        using var archive = new ZipArchive(copy, ZipArchiveMode.Read, leaveOpen: true);
        var library = Find(archive, $"bin/{platform}/{DirectMlLibrary.FileName}");
        var licence = Find(archive, LicenceEntry);
        // The library last: where it is, the licence is too.
        await WriteAsync(licence, Path.Combine(folder, LicenceFileName), limits.Licence, cancellationToken);
        var path = Path.Combine(folder, DirectMlLibrary.FileName);
        await WriteAsync(library, path, limits.Library, cancellationToken);
        return path;
    }

    private static byte[] ParseHash(string sha512)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha512);
        var hash = new byte[SHA512.HashSizeInBytes];
        var valid = sha512.Length == 2 * hash.Length
            ? Convert.FromHexString(sha512, hash, out _, out var written) == System.Buffers.OperationStatus.Done
            : Convert.TryFromBase64String(sha512, hash, out written);
        return valid && written == hash.Length ? hash : throw new ArgumentException("A SHA-512 has 128 hexadecimal digits, or 88 characters of Base64.", nameof(sha512));
    }

    private static ZipArchiveEntry Find(ZipArchive archive, string name)
    {
        var entries = archive.Entries.Where(entry => string.Equals(entry.FullName, name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return entries is [var entry] ? entry : throw new InvalidDataException("The package does not have exactly one " + name + ".");
    }

    /// <summary>Writes a file in one step. A file with the same content stays, because it can be in use.</summary>
    private static async Task WriteAsync(ZipArchiveEntry entry, string path, long limit, CancellationToken cancellationToken)
    {
        var temporary = TemporaryName(Path.GetDirectoryName(path)!);
        try
        {
            byte[] hash;
            await using (var content = entry.Open())
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                hash = await CopyAsync(content, file, limit, cancellationToken);
            }
            if (!await HasContentAsync(path, hash, cancellationToken))
            {
                File.Move(temporary, path, overwrite: true);
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static async Task<bool> HasContentAsync(string path, byte[] hash, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return false;
        }
        await using var existing = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return (await SHA512.HashDataAsync(existing, cancellationToken)).AsSpan().SequenceEqual(hash);
    }

    /// <summary>Copies at most <paramref name="limit"/> bytes and returns their SHA-512. The sizes a package states are not trusted.</summary>
    private static async Task<byte[]> CopyAsync(Stream source, Stream target, long limit, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        var buffer = new byte[1 << 17];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > limit)
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The package, or a file in it, has more than {limit} bytes."));
            }
            hash.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        await target.FlushAsync(cancellationToken);
        return hash.GetHashAndReset();
    }

    private static string TemporaryName(string folder) => Path.Combine(folder, $".directml-{Guid.NewGuid():N}.tmp");
}
