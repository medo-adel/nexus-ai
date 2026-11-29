using System.Reflection;
using Xunit;

namespace Nexus.Domain.Tests;

/// <summary>
/// SKELETON placeholder test (Phase 2). The Domain project has no entities
/// yet, so there is nothing behavioural to test. This only proves the
/// assembly loads. Real aggregate/invariant tests arrive in Phase 3+.
/// </summary>
public sealed class SkeletonTests
{
    [Fact]
    public void DomainAssembly_Loads()
    {
        var assembly = Assembly.Load("Nexus.Domain");
        Assert.NotNull(assembly);
    }
}
