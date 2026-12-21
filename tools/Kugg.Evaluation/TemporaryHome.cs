namespace Kugg.Evaluation;

/// <summary>A factory home that exists for one evaluation and is deleted afterwards.</summary>
internal sealed class TemporaryHome : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kugg-evaluation-home-");

    public TemporaryHome() => Environment.SetEnvironmentVariable("KUGG_FACTORY_HOME", folder.FullName);
    public void Dispose() => folder.Delete(true);
}
