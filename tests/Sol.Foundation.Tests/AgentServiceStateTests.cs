using System.ComponentModel;
using Sol.Infrastructure.Agent;
namespace Sol.Foundation.Tests;
public sealed class AgentServiceStateTests
{
    [Theory]
    [InlineData(5)]
    [InlineData(2)]
    [InlineData(1060)]
    [InlineData(1072)]
    public void WindowsServiceQueryFailureBecomesDiagnosticState(int code)
    {
        var state = AgentInstallation.ReadState(() => throw new Win32Exception(code));
        Assert.False(state.Running);Assert.False(state.Automatic);Assert.NotNull(state.Error);
        Assert.Contains(code.ToString(), state.Error);
    }
    [Fact] public void WrappedServiceFailureDoesNotEscapeSettings()
    {
        var state = AgentInstallation.ReadState(() => throw new InvalidOperationException("Service read failed", new Win32Exception(5)));
        Assert.NotNull(state.Error);Assert.False(state.Running);
    }
    [Fact] public void MissingServiceIsDistinctFromUnreadableService()
    {
        var state = AgentInstallation.ReadState(() => new AgentServiceState(false, false, false));
        Assert.False(state.Installed);Assert.Null(state.Error);
    }
}
