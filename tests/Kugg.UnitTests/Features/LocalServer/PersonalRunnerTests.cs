using Kugg.Cli.Features.LocalServer;

namespace Kugg.UnitTests.Features.LocalServer;

public sealed class PersonalRunnerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Selection_KeepsTheLastChoiceAndSaysWhyOnce_When_SettingsCannotBeRead(bool chosen)
    {
        // Arrange
        var readable = true;
        var reports = new List<string>();
        var sut = new PersonalRunner.Selection(() => readable ? chosen : throw new InvalidOperationException("config.json is damaged"), reports.Add);
        sut.Current();
        readable = false;

        // Act
        bool[] during = [sut.Current(), sut.Current()];
        readable = true;
        chosen = !chosen;
        var after = sut.Current();

        // Assert: a new choice counts as soon as it can be read.
        Assert.Equal([!chosen, !chosen], during);
        Assert.Equal(chosen, after);
        Assert.Equal(["config.json is damaged"], reports);
    }

    [Fact]
    public void Continue_KeepsTheRunner_When_TheServerDoesNotAnswerForHours()
    {
        // Arrange: a sleeping computer wakes for seconds at a time and the server refuses it until the clocks agree.
        var session = Guid.NewGuid();
        using var output = new StringWriter();
        var sut = new PersonalRunner.SessionMonitor(session, output);

        // Act
        bool[] silent = [sut.Continue(null, TimeSpan.Zero), sut.Continue(null, TimeSpan.FromHours(9))];
        var answered = sut.Continue(new("1", false, Session: session), TimeSpan.FromHours(10));

        // Assert: only a stopped container or another session ends the runner.
        Assert.Equal([true, true], silent);
        Assert.True(answered);
        Assert.True(output.ToString().Contains("recovered", StringComparison.Ordinal));
        Assert.False(sut.Continue(new("1", false, Session: Guid.NewGuid()), TimeSpan.FromHours(11)));
    }

    [Fact]
    public async Task SessionHandler_NamesTheKeyAndClock_When_TheServerRefusesThePoll()
    {
        // Arrange
        var refused = new StubHttpHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
        using var sut = new HttpClient(new PersonalRunner.SessionHandler(Guid.NewGuid(), () => true, refused));

        // Act
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            sut.PostAsync("http://127.0.0.1:5171/api/runner/take", null, TestContext.Current.CancellationToken));

        // Assert
        Assert.Contains("clock", error.Message);
        Assert.DoesNotContain("changed", error.Message);
    }

    [Theory]
    [InlineData(true, true, "Running")]
    [InlineData(true, false, "Not running · start it with kugg start")]
    [InlineData(false, false, "Unknown · the server does not answer")]
    public void Describe_SaysWhetherTheLocalRunnerWorks(bool answers, bool running, string expected)
    {
        // Act
        var sut = PersonalRunner.Describe(answers, running);

        // Assert
        Assert.Equal(expected, sut);
    }

    [Fact]
    public void IsRunning_FollowsTheLockOfTheRunner()
    {
        // Arrange
        var home = Directory.CreateTempSubdirectory("kugg-runner-").FullName;
        var session = Guid.NewGuid();
        try
        {
            // Act
            var before = PersonalRunner.IsRunning(home, session);
            bool during;
            using (new FileStream(Path.Combine(home, $"runner-{session:N}.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                during = PersonalRunner.IsRunning(home, session);
            var after = PersonalRunner.IsRunning(home, session);

            // Assert: a lock file that a stopped runner left behind does not count.
            Assert.Equal([false, true, false], [before, during, after]);
        }
        finally { Directory.Delete(home, true); }
    }
}
