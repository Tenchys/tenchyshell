using TenchyShell.Core.Windows;

namespace TenchyShell.Core.Session;

public enum SupervisorPhase { Preparing, Starting, Active, ExitRequested, Recovering, WindowsPending, WindowsConfirmed, Finished }

/// <summary>Serializa las decisiones de sesión. Una generación invalida trabajo anterior.</summary>
public sealed class SupervisorState
{
    private readonly object gate = new();
    private SupervisorPhase phase = SupervisorPhase.Preparing;
    private SupervisorPhase beforeWindows = SupervisorPhase.Preparing;
    private long generation;
    private bool hostExited;
    private bool startupExpired;
    private bool finalExitAccepted;
    public SupervisorPhase Phase { get { lock (gate) return phase; } }
    public long Generation { get { lock (gate) return generation; } }
    public bool CanMutate(long expected) { lock (gate) return phase is SupervisorPhase.Starting or SupervisorPhase.Active && generation == expected; }
    public bool BeginStartup(long? expected = null) { lock (gate) { if (phase != SupervisorPhase.Preparing || expected.HasValue && generation != expected) return false; phase = SupervisorPhase.Starting; generation++; return true; } }
    public bool Activate(long? expected = null) { lock (gate) { if (phase != SupervisorPhase.Starting || expected.HasValue && generation != expected) return false; phase = SupervisorPhase.Active; generation++; return true; } }
    public bool ExpireStartup() { lock (gate) { if (phase is not (SupervisorPhase.Preparing or SupervisorPhase.Starting)) return false; startupExpired = true; phase = SupervisorPhase.ExitRequested; generation++; return true; } }
    public bool IsCurrent(SupervisorPhase expected, long version) { lock (gate) return phase == expected && generation == version; }
    public bool RequestExit(long? expected = null) { lock (gate) { if (phase != SupervisorPhase.Active || expected.HasValue && generation != expected) return false; phase = SupervisorPhase.ExitRequested; generation++; return true; } }
    /// <summary>Solo el cierre de esta generación, después de liberar el host, autoriza la salida.</summary>
    public bool CompleteExit(long expected)
    {
        lock (gate)
        {
            if (phase != SupervisorPhase.ExitRequested || generation != expected || startupExpired) return false;
            finalExitAccepted = true;
            return true;
        }
    }
    /// <summary>Una desconexión sin orden final conserva las obligaciones de recuperación.</summary>
    public bool ChannelDisconnected()
    {
        lock (gate)
        {
            if (finalExitAccepted) return true;
            BeginRecovery();
            return false;
        }
    }
    public bool CancelExit()
    {
        lock (gate)
        {
            if (startupExpired || finalExitAccepted) return false;
            if (phase == SupervisorPhase.Active) { generation++; return true; }
            if (phase == SupervisorPhase.WindowsPending && beforeWindows == SupervisorPhase.ExitRequested)
            { beforeWindows = SupervisorPhase.Active; generation++; return true; }
            if (phase == SupervisorPhase.WindowsPending && beforeWindows == SupervisorPhase.Active)
            { generation++; return true; }
            if (phase != SupervisorPhase.ExitRequested) return false;
            phase = SupervisorPhase.Active; generation++; return true;
        }
    }
    public void QueryWindows() { lock (gate) { if (phase is SupervisorPhase.WindowsPending or SupervisorPhase.WindowsConfirmed or SupervisorPhase.Finished) return; beforeWindows = phase; phase = SupervisorPhase.WindowsPending; generation++; } }
    public bool EndWindows(bool confirmed)
    {
        lock (gate)
        {
            if (phase is SupervisorPhase.WindowsConfirmed or SupervisorPhase.Finished) return false;
            if (confirmed) { phase = SupervisorPhase.WindowsConfirmed; generation++; return false; }
            if (phase != SupervisorPhase.WindowsPending) return false;
            phase = hostExited ? (finalExitAccepted && beforeWindows == SupervisorPhase.ExitRequested
                ? SupervisorPhase.Finished : SupervisorPhase.Recovering) : beforeWindows;
            generation++;
            return hostExited;
        }
    }
    public bool HostExited()
    {
        lock (gate)
        {
            hostExited = true;
            if (phase is SupervisorPhase.WindowsPending or SupervisorPhase.WindowsConfirmed or SupervisorPhase.Finished or SupervisorPhase.Recovering) return false;
            if (finalExitAccepted && phase == SupervisorPhase.ExitRequested)
            { phase = SupervisorPhase.Finished; generation++; return false; }
            phase = SupervisorPhase.Recovering; generation++; return true;
        }
    }
    public bool BeginRecovery()
    {
        lock (gate)
        {
            if (phase == SupervisorPhase.WindowsPending)
            { beforeWindows = SupervisorPhase.Recovering; generation++; return true; }
            if (phase == SupervisorPhase.Recovering) return true;
            if (phase is not (SupervisorPhase.Preparing or SupervisorPhase.Starting or SupervisorPhase.Active or SupervisorPhase.ExitRequested)) return false;
            phase = SupervisorPhase.Recovering; generation++; return true;
        }
    }
    public void Finish() { lock (gate) { phase = SupervisorPhase.Finished; generation++; } }
}

/// <summary>Solo las respuestas despachadas por el loop acreditan su salud.</summary>
public sealed class LoopHealth
{
    private long sequence;
    private long pending;
    private int misses;
    public long Probe()
    {
        if (pending != 0) misses++;
        pending = ++sequence;
        return pending;
    }
    public bool Reply(long value)
    {
        if (value != pending || pending == 0) return false;
        pending = 0; misses = 0; return true;
    }
    public bool Suspected => misses >= 3;
    public void Reset() { pending = 0; misses = 0; }
}

public readonly record struct WindowOwnership(long Handle, uint ProcessId, uint ThreadId, long ProcessCreated, int SessionId, string ClassName);

/// <summary>Solo una ocultación propia confirmada y aún identificable admite reversión.</summary>
public sealed class VisibilityLedger
{
    private readonly object gate = new();
    private readonly Dictionary<long, WindowOwnership> hidden = new();
    public void ConfirmHidden(WindowOwnership identity) { lock (gate) hidden[identity.Handle] = identity; }
    public void Forget(long handle) { lock (gate) hidden.Remove(handle); }
    public bool Owns(WindowOwnership identity) { lock (gate) return hidden.TryGetValue(identity.Handle, out var recorded) && recorded == identity; }
    public WindowOwnership[] Entries() { lock (gate) return hidden.Values.ToArray(); }
}
