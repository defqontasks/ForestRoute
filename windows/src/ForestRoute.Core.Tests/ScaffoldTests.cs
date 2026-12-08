using System.Reflection;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class ScaffoldTests
{
    [Fact]
    public void CoreAssemblyLoadsWithTheApplicationIdentity()
    {
        Assert.Equal("ForestRoute", AppIdentity.Name);
        Assert.Equal("ForestRoute.Core", typeof(AppIdentity).Assembly.GetName().Name);
    }

    [Fact]
    public void CoreHasNoUiAssemblyDependencies()
    {
        AssemblyName[] dependencies = typeof(AppIdentity).Assembly.GetReferencedAssemblies();

        Assert.DoesNotContain(dependencies, dependency =>
            dependency.Name is not null &&
            (dependency.Name.StartsWith("Microsoft.UI.", StringComparison.Ordinal) ||
             dependency.Name.StartsWith("Microsoft.WindowsAppSDK", StringComparison.Ordinal) ||
             dependency.Name is "PresentationFramework" or "System.Windows.Forms"));
    }
}
