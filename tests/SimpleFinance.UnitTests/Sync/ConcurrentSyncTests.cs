using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using SimpleFinance.Application.Common;
using SimpleFinance.Domain.Entities;
using SimpleFinance.Domain.Enums;
using SimpleFinance.Infrastructure.Jobs;
using SimpleFinance.Infrastructure.Persistence;
using SimpleFinance.Infrastructure.Sync;

namespace SimpleFinance.UnitTests.Sync;

public class ConcurrentSyncTests
{
    [Fact]
    public async Task SyncConnectionAsync_TwoConcurrentCallsSameConnection_SerializedNonOverlappingSyncLogWindows()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var connectionId = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<SimpleFinanceDbContext>()
            .UseInMemoryDatabase(connectionId.ToString())
            .Options;
        await using var seedDb = new SimpleFinanceDbContext(options);
        seedDb.Connections.Add(new Connection
        {
            Id = connectionId,
            UserId = Guid.NewGuid(),
            PluggyItemId = "item-concurrent",
            Status = ConnectionStatus.Updated,
        });
        await seedDb.SaveChangesAsync(ct);

        var enteredProvider = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseProvider = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var providerCalls = 0;
        using var lockProvider = new ObservedLock();
        var provider = new FakeFinancialDataProvider
        {
            OnGetAccounts = token =>
            {
                Interlocked.Increment(ref providerCalls);
                enteredProvider.TrySetResult();
                return releaseProvider.Task.WaitAsync(token);
            },
        };

        async Task RunSyncAsync()
        {
            await using var db = new SimpleFinanceDbContext(options);
            var sut = new SyncConnectionUseCase(provider, db, lockProvider, new FakeCategorizationService(),
                new FakeTransferDetectionService(), new NoOpBackgroundJobClient());
            await sut.SyncConnectionAsync(connectionId, SyncTrigger.Manual, ct);
        }

        var first = RunSyncAsync();
        Task second = Task.CompletedTask;
        try
        {
            await enteredProvider.Task.WaitAsync(ct);
            second = RunSyncAsync();
            await lockProvider.SecondAttempt.Task.WaitAsync(ct);

            // The PRD's same-connection sync rule allows only the first run to reach the provider.
            Assert.Equal(1, Volatile.Read(ref providerCalls));
        }
        finally
        {
            releaseProvider.SetResult();
            await Task.WhenAll(first, second);
        }

        var logs = await seedDb.SyncLogs.AsNoTracking().OrderBy(log => log.StartedAt).ToListAsync(ct);
        Assert.Equal(2, providerCalls);
        Assert.Equal(2, logs.Count);
        Assert.All(logs, log =>
        {
            Assert.NotNull(log.FinishedAt);
            Assert.Equal(SyncStatus.Success, log.Status);
        });
        Assert.True(logs[1].StartedAt >= logs[0].FinishedAt);
    }

    [Fact]
    public async Task PostgresAdvisoryLock_AcquireAndDispose_ChangesGrantedLockCount()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = TestDatabase.ConnectionString,
        }).Build();
        var provider = new PostgresAdvisoryLockProvider(configuration);
        await using var observer = new NpgsqlConnection(TestDatabase.ConnectionString);
        await observer.OpenAsync(ct);
        // PostgreSQL documents session advisory locks in pg_locks and explicit unlock on release.
        // https://www.postgresql.org/docs/current/explicit-locking.html#ADVISORY-LOCKS
        await using var count = new NpgsqlCommand("SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND granted", observer);

        Assert.Equal(0L, await count.ExecuteScalarAsync(ct));
        await using (await provider.AcquireAsync("sync-regression-test", ct))
        {
            Assert.Equal(1L, await count.ExecuteScalarAsync(ct));
        }
        Assert.Equal(0L, await count.ExecuteScalarAsync(ct));
    }

    private sealed class ObservedLock : IDistributedLockProvider, IDisposable
    {
        private readonly SemaphoreSlim _lock = new(1, 1);
        public TaskCompletionSource SecondAttempt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken ct)
        {
            var acquisition = _lock.WaitAsync(ct);
            if (!acquisition.IsCompleted)
                SecondAttempt.TrySetResult();
            await acquisition;
            return new ReleaseHandle(_lock);
        }

        public void Dispose() => _lock.Dispose();

        private sealed class ReleaseHandle(SemaphoreSlim owner) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                owner.Release();
                return ValueTask.CompletedTask;
            }
        }
    }
}
