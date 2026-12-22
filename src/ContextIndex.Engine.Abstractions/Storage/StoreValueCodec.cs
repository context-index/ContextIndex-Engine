// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text;

namespace ContextIndex.Engine.Storage;

/// <summary>
/// The cipher and the keys of <see cref="ValueProtectingIndexStore"/>: the port through which a host encrypts the values a store keeps. The
/// host owns the key (for example a data key wrapped by a profile key); the engine never stores, logs or derives it.
/// <see cref="AesGcmStoreValueCodec"/> is the engine's implementation. Implementations are thread-safe: a store calls them from several
/// readers at the same time.
/// </summary>
public interface IStoreValueCodec
{
    /// <summary>
    /// Encrypts and authenticates a value. With <paramref name="deterministic"/> false the result differs on every call. With true, equal
    /// values give equal results under one key: the store compares such values itself (content hash, passage hash, title, headings).
    /// </summary>
    /// <param name="value">The value to protect (UTF-8 or UTF-16 bytes chosen by the decorator).</param>
    /// <param name="deterministic">Whether equal values must give equal results.</param>
    byte[] Protect(ReadOnlySpan<byte> value, bool deterministic);

    /// <summary>
    /// Decrypts a value of <see cref="Protect"/>. Throws <see cref="CryptographicException"/> when the value was protected with another key
    /// or was changed, and <see cref="ArgumentException"/> when it is not a protected value at all.
    /// </summary>
    /// <param name="protectedValue">A result of <see cref="Protect"/>.</param>
    byte[] Unprotect(ReadOnlySpan<byte> protectedValue);

    /// <summary>
    /// A keyed one-way token of one keyword (the UTF-8 bytes of the lower-case word), at least 12 bytes long: equal words give equal tokens
    /// under one key, and the word cannot be computed back from it without the key. The store's full-text index holds only these tokens.
    /// </summary>
    /// <param name="word">The UTF-8 bytes of one lower-case word.</param>
    byte[] KeywordToken(ReadOnlySpan<byte> word);
}

/// <summary>
/// <see cref="IStoreValueCodec"/> with AES-256-GCM and HMAC-SHA-256, keyed by one 32-byte key from the host. Three keys are derived from
/// it with HKDF-SHA-256: one for AES-GCM, one for the synthetic nonce of deterministic values (HMAC of the value), one for keyword tokens.
/// A protected value is: version byte (1), nonce (12 bytes, random or synthetic), cipher text, tag (16 bytes).
/// Dispose it when the store is closed: that clears the derived keys from memory.
/// </summary>
public sealed class AesGcmStoreValueCodec : IStoreValueCodec, IDisposable
{
    /// <summary>The length of the key in bytes.</summary>
    public const int KeySize = 32;

    private const byte FormatVersion = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int Overhead = 1 + NonceSize + TagSize;

    private readonly byte[] _encryptionKey;
    private readonly byte[] _nonceKey;
    private readonly byte[] _keywordKey;
    private int _disposed;

    /// <summary>Creates the codec. The key is copied (derived); the caller may clear its own copy afterwards.</summary>
    /// <param name="key">32 random bytes.</param>
    /// <exception cref="ArgumentException">The key does not have <see cref="KeySize"/> bytes.</exception>
    /// <exception cref="PlatformNotSupportedException">The platform has no AES-GCM (thrown by .NET).</exception>
    public AesGcmStoreValueCodec(ReadOnlySpan<byte> key)
    {
        if (key.Length != KeySize)
        {
            throw new ArgumentException("The key must have 32 bytes.", nameof(key));
        }
        _encryptionKey = Derive(key, "encryption");
        // Fails here, not at the first value, on a platform without AES-GCM.
        using (new AesGcm(_encryptionKey, TagSize))
        {
        }
        _nonceKey = Derive(key, "nonce");
        _keywordKey = Derive(key, "keyword");
    }

    /// <inheritdoc/>
    public byte[] Protect(ReadOnlySpan<byte> value, bool deterministic)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var output = new byte[Overhead + value.Length];
        output[0] = FormatVersion;
        var nonce = output.AsSpan(1, NonceSize);
        if (deterministic)
        {
            Span<byte> mac = stackalloc byte[HMACSHA256.HashSizeInBytes];
            HMACSHA256.HashData(_nonceKey, value, mac);
            mac[..NonceSize].CopyTo(nonce);
        }
        else
        {
            RandomNumberGenerator.Fill(nonce);
        }
        using var aes = new AesGcm(_encryptionKey, TagSize);
        aes.Encrypt(nonce, value, output.AsSpan(1 + NonceSize, value.Length), output.AsSpan(1 + NonceSize + value.Length), output.AsSpan(0, 1));
        return output;
    }

    /// <inheritdoc/>
    public byte[] Unprotect(ReadOnlySpan<byte> protectedValue)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (protectedValue.Length < Overhead || protectedValue[0] != FormatVersion)
        {
            throw new ArgumentException("The value is not a protected value of this format.", nameof(protectedValue));
        }
        var length = protectedValue.Length - Overhead;
        var output = new byte[length];
        using var aes = new AesGcm(_encryptionKey, TagSize);
        aes.Decrypt(
            protectedValue.Slice(1, NonceSize), protectedValue.Slice(1 + NonceSize, length), protectedValue[(1 + NonceSize + length)..], output,
            protectedValue[..1]);
        return output;
    }

    /// <inheritdoc/>
    public byte[] KeywordToken(ReadOnlySpan<byte> word)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return HMACSHA256.HashData(_keywordKey, word);
    }

    /// <summary>Clears the derived keys; later calls throw <see cref="ObjectDisposedException"/>.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            CryptographicOperations.ZeroMemory(_encryptionKey);
            CryptographicOperations.ZeroMemory(_nonceKey);
            CryptographicOperations.ZeroMemory(_keywordKey);
        }
    }

    private static byte[] Derive(ReadOnlySpan<byte> key, string purpose)
    {
        var output = new byte[KeySize];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, key, output, [], Encoding.ASCII.GetBytes("ContextIndex.Engine value protection v1 " + purpose));
        return output;
    }
}
