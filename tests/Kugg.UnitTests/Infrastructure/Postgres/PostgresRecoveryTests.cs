using Kugg.Postgres;

namespace Kugg.UnitTests.Infrastructure.Postgres;

public sealed class PostgresRecoveryTests : IDisposable
{
    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory("kugg-db-recovery-");
    public void Dispose() => _home.Delete(true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InterruptedActivationCannotBindAnotherDatabase(bool committed)
    {
        var marker = Path.Combine(_home.FullName, ".postgres");
        var reservation = Guid.NewGuid();
        var claim = PostgresHome.Claim(marker, reservation);
        var original = File.ReadAllText(marker);
        Assert.Throws<InvalidOperationException>(() => PostgresHome.Claim(marker, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => PostgresHome.Confirm(marker, Guid.NewGuid()));
        Assert.Equal(original, File.ReadAllText(marker));

        var installed = committed ? claim : PostgresHome.Claim(marker, reservation);
        PostgresHome.Confirm(marker, installed);
        Assert.Equal(installed, Guid.Parse(File.ReadAllText(marker)));
        Assert.Throws<InvalidOperationException>(() => PostgresHome.Claim(marker, reservation));
        Assert.Throws<InvalidOperationException>(() => PostgresHome.Confirm(marker, Guid.NewGuid()));
    }

    [Fact]
    public void OnlyTheWinningHomeCanFinalizeAfterCompetingClaims()
    {
        var reservation = Guid.NewGuid();
        var first = Path.Combine(_home.FullName, "first");
        var second = Path.Combine(_home.FullName, "second");
        PostgresHome.Claim(first, reservation);
        var winner = PostgresHome.Claim(second, reservation);
        PostgresHome.Confirm(second, winner);
        Assert.Throws<InvalidOperationException>(() => PostgresHome.Confirm(first, winner));
    }

    [Fact]
    public void LegacyPendingMarkerNeedsProofThatTheDatabaseCommitted()
    {
        var marker = Path.Combine(_home.FullName, ".postgres");
        var installed = Guid.NewGuid();
        File.WriteAllText(marker, $"pending:{installed}");
        Assert.Throws<InvalidOperationException>(() => PostgresHome.Claim(marker, Guid.NewGuid()));
        PostgresHome.Confirm(marker, installed);
        Assert.Equal(installed, Guid.Parse(File.ReadAllText(marker)));
    }

    [Fact]
    public void ArchiveRetryUsesTheSameIdentityAndNeverRepeatsTheFileMove()
    {
        var operation = new PostgresArchive(_home.FullName, "orchard", "pears");
        Assert.Throws<IOException>(() => operation.Move(Guid.NewGuid(), () => throw new IOException("Refused")));
        Assert.Null(operation.Pending());
        var id = Guid.NewGuid();
        var moved = false;
        operation.Move(id, () => moved = true);
        Assert.True(moved);
        Assert.Null(new PostgresArchive(_home.FullName, "orchard", "apples").Pending());
        var recovered = new PostgresArchive(_home.FullName, "orchard", "pears");
        Assert.Equal(id, recovered.Pending());
        Assert.Throws<InvalidOperationException>(() => recovered.Move(Guid.NewGuid(), () => Assert.Fail()));
        recovered.Complete();
        Assert.Null(operation.Pending());
    }
}
