using LaptopDiagnostics.Application;

namespace LaptopDiagnostics.UnitTests;

public sealed class DatabasePolicyTests
{
    [Theory]
    [InlineData(DatabaseTarget.Development, "laptopdiagnostics_dev", true)]
    [InlineData(DatabaseTarget.Development, "laptopdiagnostics_test", false)]
    [InlineData(DatabaseTarget.IntegrationTest, "laptopdiagnostics_test", true)]
    [InlineData(DatabaseTarget.IntegrationTest, "laptopdiagnostics_dev", false)]
    [InlineData(DatabaseTarget.IntegrationTest, "postgres", false)]
    [InlineData(DatabaseTarget.IntegrationTest, null, false)]
    public void AllowsOnlyTheAssignedDatabase(DatabaseTarget target, string? database, bool expected) =>
        Assert.Equal(expected, target.Accepts(database));
}
