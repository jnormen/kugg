using Kugg.Postgres;

namespace Kugg.Tests;

// Use a fresh, isolated database. The provider keeps data across dashboard
// restarts and disposal does not reset or delete existing rows.
[CollectionDefinition(DisableParallelization = true)]
public sealed class StorageRegressionCollection : ICollectionFixture<StorageRegressionFixture> { }

public sealed class StorageRegressionFixture : IDisposable
{
    private readonly IDisposable? _scope = TestHome.Postgres is { } connection ? PostgresStorage.UsePostgres(connection) : null;

    public void Dispose() => _scope?.Dispose();
}
