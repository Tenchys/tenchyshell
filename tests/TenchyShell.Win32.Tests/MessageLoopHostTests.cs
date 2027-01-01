using TenchyShell.Win32;
using Xunit;

namespace TenchyShell.Win32.Tests;

public sealed class MessageLoopHostTests
{
    [Fact]
    public void StopWithoutAnActiveWindowReportsFailure()
    {
        using var loop = new MessageLoopHost();
        Assert.False(loop.TryStop());
    }

    [Fact]
    public void DeferredStartupRegistersRequiredHotkeysBeforeDispatchingTransition()
    {
        var events = new List<string>();
        var posted = new Queue<Action>();

        MessageLoopHost.RegisterAndNotifyHotkeys(
            requiredOnly => events.Add(requiredOnly ? "recuperación" : "opcionales"),
            () => events.Add("solicitud Explorer"),
            action =>
            {
                events.Add("encolado");
                posted.Enqueue(action);
                return true;
            },
            deferOptionalHotkeys: true);

        Assert.Equal(new[] { "recuperación", "encolado" }, events);
        posted.Dequeue()();
        Assert.Equal(new[] { "recuperación", "encolado", "solicitud Explorer" }, events);
    }

    [Fact]
    public void RequiredHotkeyRegistrationFailurePreventsTransition()
    {
        var posted = false;
        var transitionStarted = false;

        Assert.Throws<InvalidOperationException>(() => MessageLoopHost.RegisterAndNotifyHotkeys(
            _ => throw new InvalidOperationException("Registro rechazado"),
            () => transitionStarted = true,
            _ => posted = true,
            deferOptionalHotkeys: true));

        Assert.False(posted);
        Assert.False(transitionStarted);
    }

    [Fact]
    public void DeferredStartupCannotProceedWhenItsCallbackCannotBePosted()
    {
        var transitionStarted = false;
        Assert.Throws<InvalidOperationException>(() => MessageLoopHost.RegisterAndNotifyHotkeys(
            _ => { },
            () => transitionStarted = true,
            _ => false,
            deferOptionalHotkeys: true));

        Assert.False(transitionStarted);
    }

    [Fact]
    public void NormalStartupRegistersBothHotkeyKindsBeforeNotifying()
    {
        var events = new List<string>();
        MessageLoopHost.RegisterAndNotifyHotkeys(
            requiredOnly => events.Add(requiredOnly ? "recuperación" : "opcionales"),
            () => events.Add("listo"),
            _ => throw new InvalidOperationException("No se debe encolar el arranque normal"),
            deferOptionalHotkeys: false);

        Assert.Equal(new[] { "recuperación", "opcionales", "listo" }, events);
    }
}
