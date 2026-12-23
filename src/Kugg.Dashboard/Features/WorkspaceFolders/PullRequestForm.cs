namespace Kugg.Dashboard.Features.WorkspaceFolders;

/// <summary>The page where a person creates a pull request from a branch. The dashboard only links there.</summary>
internal static class PullRequestForm
{
    /// <returns>Null when the host is not known.</returns>
    internal static string? Link(string repository, string into, string branch)
    {
        if (repository.StartsWith("github.com/", StringComparison.Ordinal)) return $"https://{repository}/compare/{into}...{branch}?expand=1";
        return repository.StartsWith("dev.azure.com/", StringComparison.Ordinal)
            ? $"https://{repository}/pullrequestcreate?sourceRef={Uri.EscapeDataString(branch)}&targetRef={Uri.EscapeDataString(into)}" : null;
    }
}
