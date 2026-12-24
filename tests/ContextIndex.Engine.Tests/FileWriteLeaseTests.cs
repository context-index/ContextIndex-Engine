// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>The write lease of files, also between real processes.</summary>
public sealed class FileWriteLeaseTests : IDisposable
{
    private const string CollectionA = "collection-a";
    private const string CollectionB = "collection-b";
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(60);

    private readonly string _root = Directory.CreateTempSubdirectory("engine-lease-").FullName;

    /// <summary>Not made yet: the lease makes it.</summary>
    private string Folder => Path.Combine(_root, "state", "leases");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static async Task<IAsyncDisposable> TakeAsync(FileWriteLease lease, string store = "store", string collection = CollectionA)
    {
        var result = await lease.TryAcquireAsync(store, collection, Ct);
        Assert.NotNull(result.Lease);
        return result.Lease;
    }

    private static async Task<bool> IsFreeAsync(FileWriteLease lease, string store = "store", string collection = CollectionA)
    {
        var result = await lease.TryAcquireAsync(store, collection, Ct);
        if (result.Lease is null)
        {
            return false;
        }
        await result.Lease.DisposeAsync();
        return true;
    }

    [Fact]
    public async Task One_holder_per_store_and_collection_also_with_several_objects_in_one_process()
    {
        var one = new FileWriteLease(Folder);
        var two = new FileWriteLease(Folder);
        await using (await TakeAsync(one))
        {
            Assert.False(await IsFreeAsync(one));
            Assert.False(await IsFreeAsync(two));
            Assert.True(await IsFreeAsync(two, collection: CollectionB));
            Assert.True(await IsFreeAsync(two, store: "other"));
            Assert.True(await IsFreeAsync(new FileWriteLease(Path.Combine(_root, "other"))));
        }
        Assert.True(await IsFreeAsync(two));
    }

    [Fact]
    public async Task Ids_are_kept_apart_and_never_become_a_path()
    {
        var lease = new FileWriteLease(Folder);
        await using (await TakeAsync(lease, "a", "bc"))
        await using (await TakeAsync(lease, "ab", "c"))
        await using (await TakeAsync(lease, "", "../../outside"))
        await using (await TakeAsync(lease, "nul", "a:b\\c*\n"))
        {
            Assert.False(await IsFreeAsync(lease, "ab", "c"));
        }
        var files = Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories).Where(File.Exists).ToArray();
        Assert.Equal(4, files.Length);
        Assert.All(files, file =>
        {
            Assert.Equal(Folder, Path.GetDirectoryName(file));
            Assert.Matches("^[0-9a-f]{64}[.]lease$", Path.GetFileName(file));
            Assert.Equal(0, new FileInfo(file).Length);
        });
    }

    [Fact]
    public async Task Disposing_twice_does_not_free_the_lease_of_the_next_holder()
    {
        var lease = new FileWriteLease(Folder);
        var first = await TakeAsync(lease);
        await first.DisposeAsync();
        await using (await TakeAsync(lease))
        {
            await first.DisposeAsync();
            Assert.False(await IsFreeAsync(lease));
        }
    }

    [Fact]
    public async Task A_lease_that_nobody_refers_to_stays_held_until_the_process_ends()
    {
        var lease = new FileWriteLease(Folder);
        using var other = await OtherApp.StartAsync("forget", Folder, "store", CollectionA);
        Assert.Equal("ready", await other.ReadAsync());
        Assert.False(await IsFreeAsync(lease));
        other.Continue();
        other.WaitForEnd();
        Assert.True(await IsFreeAsync(lease));
    }

    [Fact]
    public async Task A_wait_ends_when_the_lease_is_freed()
    {
        var clock = new VirtualTimeProvider();
        var lease = new FileWriteLease(Folder) { TimeProvider = clock };
        var holder = await TakeAsync(lease);
        var waiting = lease.AcquireAsync("store", CollectionA, Timeout.InfiniteTimeSpan, Ct).AsTask();
        await StepAsync(clock, waiting, TimeSpan.FromHours(1));
        Assert.False(waiting.IsCompleted);
        await holder.DisposeAsync();
        await StepAsync(clock, waiting, TimeSpan.FromSeconds(1));
        await using (Assert.IsAssignableFrom<IAsyncDisposable>((await waiting.WaitAsync(Soon, Ct)).Lease))
        {
            Assert.False(await IsFreeAsync(lease));
        }
    }

    [Fact]
    public async Task A_wait_ends_busy_at_the_end_of_its_time_and_not_before()
    {
        var clock = new VirtualTimeProvider();
        var lease = new FileWriteLease(Folder) { TimeProvider = clock };
        await using var holder = await TakeAsync(lease);
        Assert.Null((await lease.AcquireAsync("store", CollectionA, TimeSpan.Zero, Ct)).Lease);

        var waiting = lease.AcquireAsync("store", CollectionA, TimeSpan.FromMilliseconds(250), Ct).AsTask();
        foreach (var step in new[] { 100, 100, 49 })
        {
            await StepAsync(clock, waiting, TimeSpan.FromMilliseconds(step));
            Assert.False(waiting.IsCompleted);
        }
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Null((await waiting.WaitAsync(Soon, Ct)).Lease);
    }

    /// <summary>Moves the clock once the wait has set its timer.</summary>
    private static async Task StepAsync(VirtualTimeProvider clock, Task waiting, TimeSpan time)
    {
        await SettleAsync();
        clock.Advance(time);
        await SettleAsync();

        async Task SettleAsync()
        {
            var watch = Stopwatch.StartNew();
            while (clock.ActiveTimers == 0 && !waiting.IsCompleted)
            {
                Assert.True(watch.Elapsed < Soon);
                await Task.Delay(1, Ct);
            }
        }
    }

    [Fact]
    public async Task Cancelling_ends_a_wait_and_takes_nothing()
    {
        var lease = new FileWriteLease(Folder);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using (await TakeAsync(lease))
        {
            var waiting = lease.AcquireAsync("store", CollectionA, Timeout.InfiniteTimeSpan, cancel.Token).AsTask();
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Soon, Ct));
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await lease.TryAcquireAsync("store", CollectionA, cancel.Token));
        Assert.True(await IsFreeAsync(lease));
    }

    [Fact]
    public async Task Wrong_arguments_are_refused()
    {
        Assert.ThrowsAny<ArgumentException>(() => new FileWriteLease(" "));
        var lease = new FileWriteLease(Folder);
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await lease.TryAcquireAsync(null!, "", Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await lease.TryAcquireAsync("", null!, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await lease.AcquireAsync("", "", TimeSpan.FromSeconds(-1), Ct));
        Assert.False(Directory.Exists(Folder));
    }

    /// <summary>A file system without locks: opening always succeeds. A lease that trusted it would be given to two processes.</summary>
    [Fact]
    public async Task A_file_system_that_does_not_lock_is_refused()
    {
        var lease = new FileWriteLease(Folder, path => File.OpenHandle(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite));
        var error = await Assert.ThrowsAsync<StoreFailureException>(async () => await lease.TryAcquireAsync("store", CollectionA, Ct));
        Assert.Equal(EngineMessageCodes.WriteLeaseUnavailable, error.ErrorCode);
        Assert.True(await IsFreeAsync(new FileWriteLease(Folder)));
    }

    [Fact]
    public async Task A_folder_that_cannot_be_written_is_an_error_and_not_busy()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "state"), "a file, not a folder", Ct);
        var lease = new FileWriteLease(Folder);
        var error = await Assert.ThrowsAsync<StoreFailureException>(async () => await lease.AcquireAsync("store", CollectionA, Soon, Ct));
        Assert.Equal(EngineMessageCodes.WriteLeaseUnavailable, error.ErrorCode);
        Assert.NotNull(error.InnerException);
        Assert.DoesNotContain(_root, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Another_process_is_kept_out_until_the_holder_frees_the_lease()
    {
        var lease = new FileWriteLease(Folder);
        using var other = await OtherApp.StartAsync("hold", Folder, "store", CollectionA);
        Assert.Equal("ready", await other.ReadAsync());
        Assert.False(await IsFreeAsync(lease));
        Assert.True(await IsFreeAsync(lease, collection: CollectionB));

        // Freed by the holder, which goes on running.
        other.Continue();
        Assert.Equal("released", await other.ReadAsync());
        await using (await TakeAsync(lease))
        {
            using var third = await OtherApp.StartAsync("hold", Folder, "store", CollectionA);
            Assert.Equal("busy", await third.ReadAsync());
            Assert.False(other.HasExited);
        }
    }

    [Fact]
    public async Task The_lease_of_a_killed_process_is_free_at_once_although_its_file_stays()
    {
        var lease = new FileWriteLease(Folder);
        using var other = await OtherApp.StartAsync("hold", Folder, "store", CollectionA);
        Assert.Equal("ready", await other.ReadAsync());
        var waiting = lease.AcquireAsync("store", CollectionA, Soon, Ct).AsTask();
        await Task.Delay(300, Ct);
        Assert.False(waiting.IsCompleted);

        other.Kill();
        Assert.Single(Directory.GetFiles(Folder));
        await using (Assert.IsAssignableFrom<IAsyncDisposable>((await waiting).Lease))
        {
            Assert.False(await IsFreeAsync(lease));
        }
    }

    [Fact]
    public async Task A_process_the_holder_starts_does_not_keep_the_lease()
    {
        var lease = new FileWriteLease(Folder);
        var holder = await TakeAsync(lease);
        using var child = await OtherApp.StartAsync("hold", Path.Combine(_root, "elsewhere"), "store", CollectionA);
        Assert.Equal("ready", await child.ReadAsync());
        await holder.DisposeAsync();
        Assert.True(await IsFreeAsync(lease));
        Assert.False(child.HasExited);
    }

    [Fact]
    public async Task Two_processes_never_write_at_the_same_time()
    {
        const int Times = 200;
        var file = Path.Combine(_root, "number");
        await File.WriteAllTextAsync(file, "0", Ct);
        using var one = await OtherApp.StartAsync("count", Folder, file, $"{Times}");
        using var two = await OtherApp.StartAsync("count", Folder, file, $"{Times}");
        Assert.Equal(["ready", "ready"], [await one.ReadAsync(), await two.ReadAsync()]);
        one.Continue();
        two.Continue();
        Assert.Equal(["done", "done"], [await one.ReadAsync(), await two.ReadAsync()]);
        Assert.Equal($"{2 * Times}", await File.ReadAllTextAsync(file, Ct));
    }

    [Fact]
    public async Task An_index_run_is_cancelled_while_another_process_writes_and_runs_after_that_one_died()
    {
        await using var store = new InMemoryIndexStore();
        var opened = await EngineStoreOpener.OpenAsync(store, cancellationToken: Ct);
        var connector = new ScriptedConnector();
        connector.Set("a", "alpha");
        var source = ConnectorSource.Create(Guid.NewGuid(), connector);
        var pipeline = new IndexPipeline(
            store, opened, new InMemoryRunJournal(), new IndexPipelineOptions { WriteLease = new FileWriteLease(Folder) });
        using var other = await OtherApp.StartAsync("hold", Folder, opened.Info.InstanceId!, CollectionA);
        Assert.Equal("ready", await other.ReadAsync());

        var refused = await pipeline.RunAsync(CollectionA, [source], cancellationToken: Ct);
        Assert.Equal((IndexRunState.Cancelled, EngineMessageCodes.IndexingElsewhere), (refused.Run.State, refused.Run.ReasonCode));
        Assert.Empty(connector.TakeReads());

        other.Kill();
        var done = await pipeline.RunAsync(CollectionA, [source], cancellationToken: Ct);
        Assert.Equal(IndexRunState.Completed, done.Run.State);
        Assert.Equal(["a"], connector.TakeReads());
    }

    /// <summary>A second process.</summary>
    private sealed class OtherApp : IDisposable
    {
        private const string Name = "ContextIndex.Engine.OtherApp";
        private readonly Process _process;

        private OtherApp(Process process) => _process = process;

        public bool HasExited => _process.HasExited;

        public static Task<OtherApp> StartAsync(params string[] arguments) => Task.Run(() =>
        {
            var tests = Path.Combine(PackageClosure.RepositoryRoot(), "tests");
            var output = Path.GetRelativePath(
                Path.Combine(tests, typeof(FileWriteLeaseTests).Assembly.GetName().Name!), AppContext.BaseDirectory);
            // <root>/shared/Microsoft.NETCore.App/<version>/ belongs to <root>/dotnet.
            var host = Path.GetFullPath(Path.Combine(
                RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
            return new OtherApp(Process.Start(new ProcessStartInfo(host, ["exec", Path.Combine(tests, Name, output, Name + ".dll"), .. arguments])
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true,
            })!);
        });

        public void Continue() => _process.StandardInput.WriteLine();

        public Task<string?> ReadAsync() => _process.StandardOutput.ReadLineAsync(Ct).AsTask().WaitAsync(Soon, Ct);

        /// <summary>
        /// Not WaitForExitAsync: on Windows it can return as soon as the process has an exit code, up to 0.1 s before its files are closed.
        /// </summary>
        public void WaitForEnd() => Assert.True(_process.WaitForExit(Soon));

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
