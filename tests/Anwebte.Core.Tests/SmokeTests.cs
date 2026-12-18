namespace Anwebte.Core.Tests;

public class SmokeTests
{
    [Fact]
    public void Piml_IsReachable() => Assert.Equal("1.2.0", Piml.Piml.SpecVersion);
}
