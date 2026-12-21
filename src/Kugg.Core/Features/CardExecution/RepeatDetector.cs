namespace Kugg.Features.CardExecution;

/// <summary>
/// Notices an agent that has stopped making progress: the same tool call again and again, or two
/// calls taking turns. It compares whole calls (the tool and all of its input), so editing one file
/// ten times with different content is work, and running the identical command ten times is not.
/// Every AI CLI's stream reader feeds it, so the check is the same whichever CLI runs the step.
/// </summary>
public sealed class RepeatDetector
{
    /// <summary>Enough history to see the longest pattern any sensible limit asks for.</summary>
    private const int History = 128;

    private readonly List<string> _actions = [];

    /// <summary>How many times in a row the agent's latest action, or its latest pair of actions, has occurred.</summary>
    public int Repeats { get; private set; }

    public void Observe(string action)
    {
        _actions.Add(action);
        if (_actions.Count > History) _actions.RemoveAt(0);
        var last = _actions.Count - 1;
        var alternates = last >= 1 && _actions[last] != _actions[last - 1];
        Repeats = Math.Max(Runs(period: 1), alternates ? Runs(period: 2) : 0);
    }

    /// <summary>How many times the last <paramref name="period"/> actions repeat, back to back, at the end.</summary>
    private int Runs(int period)
    {
        var runs = 0;
        for (var end = _actions.Count; end >= period; end -= period)
        {
            for (var i = 1; i <= period; i++)
                if (_actions[end - i] != _actions[^i]) return runs;
            runs++;
        }
        return runs;
    }
}
