using DesktopOps.Core.Execution;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Execution;

public sealed class ExecutionStateMachineTests
{
    [Fact]
    public void Allows_Created_To_Running()
    {
        var machine = new ExecutionStateMachine();

        machine.TransitionTo(ExecutionState.Running);

        machine.State.Should().Be(ExecutionState.Running);
        machine.CanTransitionTo(ExecutionState.Completed).Should().BeTrue();
        machine.CanTransitionTo(ExecutionState.Failed).Should().BeTrue();
        machine.CanTransitionTo(ExecutionState.Cancelled).Should().BeTrue();
    }

    [Fact]
    public void Rejects_Invalid_Transition()
    {
        var machine = new ExecutionStateMachine();

        var action = () => machine.TransitionTo(ExecutionState.Completed);

        action.Should().Throw<InvalidOperationException>();
        machine.State.Should().Be(ExecutionState.Created);
    }

    [Fact]
    public void Terminal_State_Cannot_Transition_Again()
    {
        var machine = new ExecutionStateMachine();
        machine.TransitionTo(ExecutionState.Running);
        machine.TransitionTo(ExecutionState.Completed);

        var action = () => machine.TransitionTo(ExecutionState.Failed);

        action.Should().Throw<InvalidOperationException>();
        machine.State.Should().Be(ExecutionState.Completed);
    }

    [Fact]
    public void Raises_StateChanged_Event()
    {
        var machine = new ExecutionStateMachine();
        ExecutionStateChangedEventArgs? captured = null;
        machine.StateChanged += (_, args) => captured = args;

        machine.TransitionTo(ExecutionState.Running);

        captured.Should().NotBeNull();
        captured!.PreviousState.Should().Be(ExecutionState.Created);
        captured.NewState.Should().Be(ExecutionState.Running);
    }
}
