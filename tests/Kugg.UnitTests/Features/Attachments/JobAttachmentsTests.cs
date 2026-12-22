using System.Text;
using Kugg.Features.Attachments;
using Kugg.Infrastructure.Home;

namespace Kugg.UnitTests.Features.Attachments;

public sealed class JobAttachmentsTests : IDisposable
{
    private static readonly byte[] Png = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0];
    private readonly DirectoryInfo _job = Directory.CreateTempSubdirectory("kugg-attached-");
    private readonly List<string> _uploads = [];

    public void Dispose()
    {
        foreach (var id in _uploads) JobAttachments.Discard(id);
        _job.Delete(recursive: true);
    }

    private Attachment Save(string? name, byte[] content)
    {
        var saved = JobAttachments.Save(name, content);
        _uploads.Add(saved.Id);
        return saved;
    }

    [Theory]
    [InlineData("../../etc/shot.png", "shot.png")]
    [InlineData("C:\\Users\\me\\Skärmbild 1.PNG", "Skärmbild-1.png")]
    [InlineData("a\"$(rm).png", "a---rm.png")]
    [InlineData("con.png", "file-con.png")]
    [InlineData(".png.png", "png.png")]
    public void Save_KeepsAPlainFileName(string name, string expected)
    {
        // Act
        var sut = Save(name, Png);

        // Assert
        Assert.Equal((expected, (long)Png.Length), (sut.Name, sut.Size));
    }

    [Theory]
    [InlineData("page.html", "<script>alert(1)</script>", "cannot be attached")]
    [InlineData("drawing.svg", "<svg onload='alert(1)'/>", "cannot be attached")]
    [InlineData("shot.png", "<script>alert(1)</script>", "do not match")]
    [InlineData("scan.pdf", "not a pdf", "do not match")]
    [InlineData("notes", "no type", "cannot be attached")]
    [InlineData("empty.txt", "", "is empty")]
    public void Save_RefusesWhatItCannotTrust(string name, string content, string reason)
    {
        // Act
        var sut = Assert.Throws<InvalidDataException>(() => Save(name, Encoding.UTF8.GetBytes(content)));

        // Assert
        Assert.Contains(reason, sut.Message);
    }

    [Fact]
    public void Save_RefusesBinaryNamedAsTextAndTooLargeFiles()
    {
        // Act
        var binary = Assert.Throws<InvalidDataException>(() => Save("app.log", [0xFF, 0xFE, 65, 0]));
        var large = Assert.Throws<InvalidDataException>(() => Save("big.txt", new byte[JobAttachments.MaxFileBytes + 1]));

        // Assert
        Assert.Contains("UTF-8", binary.Message);
        Assert.Contains("8 MiB", large.Message);
    }

    [Fact]
    public void CopyTo_KeepsBothFilesWithTheSameName()
    {
        // Arrange
        var ids = new[] { Save("log.txt", "one"u8.ToArray()).Id, Save("LOG.txt", "two"u8.ToArray()).Id };

        // Act
        JobAttachments.CopyTo(_job.FullName, JobAttachments.Find(ids));
        var sut = JobAttachments.In(_job.FullName);

        // Assert
        Assert.Equal(["LOG-2.txt", "log.txt"], sut.Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["one", "two"], sut.Select(f => File.ReadAllText(f.FullName)).Order());
    }

    [Theory]
    [InlineData("../../cards")]
    [InlineData("00000000000000000000000000000000")]
    public void Find_RefusesAnUnknownUpload(string id)
    {
        // Act
        var sut = Assert.Throws<InvalidDataException>(() => JobAttachments.Find([id]));

        // Assert
        Assert.Contains("add it again", sut.Message);
    }

    [Fact]
    public void Save_RemovesUploadsNoJobTookWithinADay()
    {
        // Arrange
        var old = Save("old.txt", "old"u8.ToArray());
        Directory.SetLastWriteTimeUtc(Path.Combine(KuggHome.Directory, "uploads", old.Id), DateTime.UtcNow.AddDays(-2));

        // Act
        var recent = Save("new.txt", "new"u8.ToArray());

        // Assert
        Assert.Throws<InvalidDataException>(() => JobAttachments.Find([old.Id]));
        Assert.Single(JobAttachments.Find([recent.Id]));
    }

    [Theory]
    [InlineData("../feature.md")]
    [InlineData("missing.png")]
    [InlineData("page.html")]
    [InlineData(null)]
    public void Resolve_FindsOnlyAttachedFiles(string? name)
    {
        // Arrange
        File.WriteAllText(Path.Combine(_job.FullName, "feature.md"), "request");
        JobAttachments.CopyTo(_job.FullName, JobAttachments.Find([Save("shot.png", Png).Id]));

        // Act
        var sut = JobAttachments.Resolve(_job.FullName, name);

        // Assert
        Assert.Null(sut);
        Assert.NotNull(JobAttachments.Resolve(_job.FullName, "shot.png"));
    }
}
