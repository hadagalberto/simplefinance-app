using Microsoft.EntityFrameworkCore;

namespace SimpleFinance.UnitTests;

internal static class TestDatabaseSetup
{
    public static async Task Main()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var db = TestDatabase.CreateContext();
        await db.Database.MigrateAsync(timeout.Token);
    }
}
