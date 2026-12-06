using Microsoft.EntityFrameworkCore;
using SimpleFinance.Infrastructure.Persistence;

namespace SimpleFinance.UnitTests;

internal static class TestDatabase
{
    public static string ConnectionString { get; } = ReadConnectionString();

    public static SimpleFinanceDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<SimpleFinanceDbContext>()
            .UseNpgsql(ConnectionString, options => options.UseVector())
            .Options);

    private static string ReadConnectionString()
    {
        if (!ushort.TryParse(Environment.GetEnvironmentVariable("SIMPLEFINANCE_TEST_DB_PORT"), out var port) || port == 0)
        {
            throw new InvalidOperationException("Start the test database with node scripts/test.mjs backend.");
        }

        return $"Host=127.0.0.1;Port={port};Database=postgres;Username=postgres;SSL Mode=Disable;Pooling=false;Timeout=5;Command Timeout=10";
    }
}
