namespace TenchyShell.App;

/// <summary>Coordina la intención de cierre con las señales de reanudación de ambos procesos.</summary>
internal sealed class DeferredStopState
{
    private readonly object gate = new();
    private bool pending;
    private bool waiting;
    private bool scheduled;
    private long signal;

    public long SignalVersion { get { lock (gate) return signal; } }
    public bool Pending { get { lock (gate) return pending; } }
    public bool Waiting { get { lock (gate) return waiting; } }

    public void Resume() { lock (gate) { signal++; waiting = false; } }

    public void Defer(bool waitForSignal, long observedSignal)
    {
        lock (gate) { pending = true; waiting = waitForSignal && signal == observedSignal; }
    }

    public void Clear() { lock (gate) { pending = false; waiting = false; } }

    public bool TrySchedule(out long observedSignal)
    {
        lock (gate)
        {
            observedSignal = signal;
            if (!pending || waiting || scheduled) return false;
            scheduled = true;
            return true;
        }
    }

    public bool FinishSchedule(long observedSignal, bool completed)
    {
        lock (gate)
        {
            scheduled = false;
            if (completed || (!waiting && signal == observedSignal)) { pending = false; waiting = false; }
            return pending && !waiting;
        }
    }
}
