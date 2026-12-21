namespace Kugg.Features.Runners;

/// <summary>Charge each entry before allocating its data, including empty files and deletions.</summary>
internal sealed class RunnerFileBudget
{
    private int _files;
    private long _remaining = RunnerLimits.MaxBundleBytes;

    internal bool Fits(long length) => _files < RunnerLimits.MaxFiles && length <= _remaining;

    internal void Charge(long length)
    {
        if (++_files > RunnerLimits.MaxFiles || length > _remaining)
            throw new InvalidDataException($"Runner files exceed the limit of {RunnerLimits.MaxFiles} entries or {RunnerLimits.MaxBundleBytes} bytes per transfer.");
        _remaining -= length;
    }

    internal void Validate(RunnerFile file, bool report)
    {
        if (file == null || (!file.Deleted && file.Content == null))
            throw new InvalidDataException("Missing runner file or content.");
        if (file.Deleted && !report)
            throw new InvalidDataException("An assignment cannot contain deleted files.");
        var length = 0;
        if (!file.Deleted && !System.Buffers.Text.Base64.IsValid(file.Content, out length))
            throw new InvalidDataException("Invalid base64 file content.");
        if (report && length > RunnerLimits.MaxFileBytes)
            throw new InvalidDataException($"Runner file exceeds {RunnerLimits.MaxFileBytes} bytes.");
        Charge(length);
    }

    internal string Read(FileStream stream)
    {
        var length = stream.Length;
        Charge(length);
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("File changed during runner transfer.");
        return Convert.ToBase64String(bytes);
    }
}
