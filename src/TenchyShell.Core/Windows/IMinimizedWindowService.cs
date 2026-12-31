namespace TenchyShell.Core.Windows;

public interface IMinimizedWindowService
{
    MinimizedWindowMenuState GetCurrentState();

    WorkspaceFocusResult RestoreAndFocus(MinimizedWindowEntry entry);

    Task<WorkspaceFocusResult> RestoreAndFocusAsync(MinimizedWindowEntry entry) =>
        Task.FromResult(RestoreAndFocus(entry));
}
