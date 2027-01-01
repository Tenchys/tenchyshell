namespace TenchyShell.Workspaces;

public sealed class WorkspaceOperationResult
{
    private WorkspaceOperationResult(bool succeeded, string? error, WorkspaceOperationFailure? failure)
    {
        Succeeded = succeeded;
        Error = error;
        FailureKind = failure;
    }

    public bool Succeeded { get; }

    public string? Error { get; }

    public WorkspaceOperationFailure? FailureKind { get; }

    public static WorkspaceOperationResult Success() => new(true, null, null);

    public static WorkspaceOperationResult Failure(string error, WorkspaceOperationFailure kind = WorkspaceOperationFailure.Rejected) =>
        new(false, error, kind);
}

public enum WorkspaceOperationFailure
{
    Rejected,
    InvalidWorkspace,
    NoForegroundWindow,
    OperationInProgress
}
