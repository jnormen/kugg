namespace Kugg.Cli.Infrastructure.Client;

public sealed record GitContext(string? Root, string? RemoteUrl, string? Branch, string? UserName);
