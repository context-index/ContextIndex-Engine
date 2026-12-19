// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections;
using System.Text;

namespace ContextIndex.Engine.Storage;

/// <summary>
/// The key sets of an emulated sweep run kept in temporary files instead of memory (design 3.3: the emulated sweep spills above
/// <see cref="IndexStoreBase.SweepSpillThreshold"/> keys). Keys are partitioned by an ordinal hash into buckets of about half the
/// threshold; every bucket has one file of unseen keys (written once at the start) and one file of keys marked seen (appended).
/// At the end each bucket's seen keys are loaded, its unseen keys streamed and the difference written to a result file, so memory
/// stays bounded by one bucket. Files are created with <see cref="FileOptions.DeleteOnClose"/>: an abandoned run leaves nothing
/// behind once its handles are released. Not thread-safe: the owner serialises the calls.
/// </summary>
internal sealed class SpilledKeySet : IDisposable
{
    private const int BufferSize = 1 << 16;

    private readonly string _directory;
    private readonly Bucket[] _buckets;

    private SpilledKeySet(string directory, int bucketCount)
    {
        _directory = directory;
        _buckets = new Bucket[bucketCount];
        try
        {
            for (var i = 0; i < bucketCount; i++)
            {
                _buckets[i] = new Bucket(CreateFile(directory), CreateFile(directory));
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Number of files this set holds open (two per bucket).</summary>
    public int FileCount => _buckets.Length * 2;

    /// <summary>Writes <paramref name="unseen"/> to bucket files and returns the set.</summary>
    public static SpilledKeySet Create(IReadOnlyCollection<string> unseen, int threshold, string directory)
    {
        var bucketCount = Math.Max(1, (int)Math.Ceiling(unseen.Count / Math.Max(1.0, threshold / 2.0)));
        var set = new SpilledKeySet(directory, bucketCount);
        try
        {
            foreach (var key in unseen)
            {
                set._buckets[set.BucketOf(key)].Unseen.Write(key);
            }
            foreach (var bucket in set._buckets)
            {
                bucket.Unseen.Flush();
            }
            return set;
        }
        catch
        {
            set.Dispose();
            throw;
        }
    }

    public void MarkSeen(IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            _buckets[BucketOf(key)].Seen.Write(key);
        }
        foreach (var bucket in _buckets)
        {
            bucket.Seen.Flush();
        }
    }

    /// <summary>The keys never marked seen, as a file-backed collection that may be enumerated several times.</summary>
    public FileKeyCollection TakeUnseen()
    {
        var result = new KeyFile(CreateFile(_directory));
        var count = 0;
        try
        {
            foreach (var bucket in _buckets)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var key in bucket.Seen.ReadAll())
                {
                    seen.Add(key);
                }
                foreach (var key in bucket.Unseen.ReadAll())
                {
                    if (!seen.Contains(key))
                    {
                        result.Write(key);
                        count++;
                    }
                }
            }
            result.Flush();
            return new FileKeyCollection(result, count);
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var bucket in _buckets)
        {
            bucket?.Unseen.Dispose();
            bucket?.Seen.Dispose();
        }
    }

    private int BucketOf(string key) => (int)((uint)StringComparer.Ordinal.GetHashCode(key) % (uint)_buckets.Length);

    private static FileStream CreateFile(string directory)
    {
        // The file name is built from constants and a random GUID only.
        var path = Path.Combine(directory, "contextindex-sweep-" + Guid.NewGuid().ToString("N") + ".tmp");
        return new FileStream(
            path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, BufferSize, FileOptions.DeleteOnClose);
    }

    private sealed record Bucket(KeyFile Unseen, KeyFile Seen)
    {
        public Bucket(FileStream unseen, FileStream seen)
            : this(new KeyFile(unseen), new KeyFile(seen))
        {
        }
    }

    /// <summary>One temporary file of length-prefixed UTF-8 keys.</summary>
    internal sealed class KeyFile(FileStream stream) : IDisposable
    {
        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        private readonly BinaryWriter _writer = new(stream, Utf8, leaveOpen: true);

        public void Write(string key) => _writer.Write(key);

        public void Flush() => _writer.Flush();

        public IEnumerable<string> ReadAll()
        {
            _writer.Flush();
            var end = stream.Position;
            stream.Position = 0;
            using var reader = new BinaryReader(stream, Utf8, leaveOpen: true);
            try
            {
                while (stream.Position < end)
                {
                    yield return reader.ReadString();
                }
            }
            finally
            {
                stream.Position = end;
            }
        }

        public void Dispose()
        {
            _writer.Dispose();
            stream.Dispose();
        }
    }
}

/// <summary>A read-only key collection backed by a temporary file; disposing it deletes the file.</summary>
internal sealed class FileKeyCollection : IReadOnlyCollection<string>, IDisposable
{
    private readonly SpilledKeySet.KeyFile _file;

    internal FileKeyCollection(SpilledKeySet.KeyFile file, int count)
    {
        _file = file;
        Count = count;
    }

    public int Count { get; }

    public IEnumerator<string> GetEnumerator() => _file.ReadAll().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public void Dispose() => _file.Dispose();
}
