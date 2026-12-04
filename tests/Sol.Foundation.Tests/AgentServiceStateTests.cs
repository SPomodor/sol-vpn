using System.ComponentModel;
using Sol.Infrastructure.Agent;
namespace Sol.Foundation.Tests;
public sealed class AgentServiceStateTests
{
    [Fact]
    public void ConfigurationReadFailurePreservesExistingRunningService()
    {
        var state = AgentInstallation.ReadState(() => System.ServiceProcess.ServiceControllerStatus.Running,
            () => throw new Win32Exception(2));
        Assert.True(state.Installed);
        Assert.True(state.Running);
        Assert.NotNull(state.Error);
    }
    [Theory]
    [InlineData(5)]
    [InlineData(2)]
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
        var state = AgentInstallation.ReadState(() => throw new Win32Exception(1060));
        Assert.False(state.Installed);Assert.Null(state.Error);
    }
}
