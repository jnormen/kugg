namespace Kugg.Cli.Infrastructure.Client;

public sealed record CardDocument(string Path, string? Tone, DateTimeOffset Written);
