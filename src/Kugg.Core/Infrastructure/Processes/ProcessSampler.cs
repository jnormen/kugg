using System.ComponentModel;
using System.Diagnostics;

namespace Kugg.Infrastructure.Processes;

// Direct child only. A short-lived process may exit before any counter is available.
public sealed record ProcessUsage(int Samples, long? SampledCpuMs, long? MaxSampledBytes);

internal sealed class ProcessSampler : IDisposable
{
    private readonly Process _process;
    private readonly Action<ProcessUsage> _report;
    private readonly Timer _timer;
    private readonly Lock _gate = new();
    private bool _done;
    private int _samples;
    private long? _cpu, _bytes;

    internal ProcessSampler(Process process, Action<ProcessUsage> report)
    {
        _process = process;
        _report = report;
        Sample();
        _timer = new Timer(_ => Sample(), null, 500, 500);
    }

    private void Sample()
    {
        lock (_gate)
        {
            if (_done) return;
            try
            {
                _process.Refresh();
                if (_process.HasExited) return;
                _samples++;
                var bytes = _process.WorkingSet64;
                if (bytes > 0) _bytes = Math.Max(_bytes ?? 0, bytes);
                _cpu = (long)_process.TotalProcessorTime.TotalMilliseconds;
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException or IOException)
            {
                // An unavailable OS counter or racing exit must never change execution.
            }
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        lock (_gate) _done = true;
        if (_samples > 0) _report(new(_samples, _cpu, _bytes));
    }
}
