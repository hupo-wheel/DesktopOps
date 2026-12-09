namespace DesktopOps.Core.Execution;

/// <summary>运行状态变更事件参数。</summary>
/// <param name="previousState">变更前状态。</param>
/// <param name="newState">变更后状态。</param>
public sealed class ExecutionStateChangedEventArgs(ExecutionState previousState, ExecutionState newState) : EventArgs
{
    /// <summary>变更前状态。</summary>
    public ExecutionState PreviousState { get; } = previousState;

    /// <summary>变更后状态。</summary>
    public ExecutionState NewState { get; } = newState;
}

/// <summary>校验运行状态转换的状态机。</summary>
public sealed class ExecutionStateMachine
{
    private static readonly Dictionary<ExecutionState, ExecutionState[]> Transitions = new()
        {
            [ExecutionState.Created] = [ExecutionState.Running],
            [ExecutionState.Running] = [ExecutionState.Completed, ExecutionState.Failed, ExecutionState.Cancelled],
            [ExecutionState.Completed] = [],
            [ExecutionState.Failed] = [],
            [ExecutionState.Cancelled] = []
        };

    /// <summary>当前状态。</summary>
    public ExecutionState State { get; private set; } = ExecutionState.Created;

    /// <summary>状态发生变更时触发。</summary>
    public event EventHandler<ExecutionStateChangedEventArgs>? StateChanged;

    /// <summary>判断是否允许转换到目标状态。</summary>
    /// <param name="next">目标状态。</param>
    /// <returns>允许时为 true。</returns>
    public bool CanTransitionTo(ExecutionState next)
        => Transitions[State].Contains(next);

    /// <summary>转换到目标状态。</summary>
    /// <param name="next">目标状态。</param>
    /// <exception cref="InvalidOperationException">状态转换不合法时抛出。</exception>
    public void TransitionTo(ExecutionState next)
    {
        if (!CanTransitionTo(next))
        {
            throw new InvalidOperationException($"不允许从 {State} 转换到 {next}。");
        }

        var previous = State;
        State = next;
        StateChanged?.Invoke(this, new ExecutionStateChangedEventArgs(previous, next));
    }
}
