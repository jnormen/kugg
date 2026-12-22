namespace Kugg.Cli.Infrastructure.Client;

/// <summary>A file the server keeps until a job takes it by its ID.</summary>
public sealed record UploadedFile(string Id, string Name, long Size);
