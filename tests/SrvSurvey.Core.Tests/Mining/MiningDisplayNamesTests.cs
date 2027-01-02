using System.Text.Json;
using SrvSurvey.Core.Mining;

namespace SrvSurvey.Core.Tests.Mining;

public sealed class MiningDisplayNamesTests
{
    [Theory]
    [InlineData("Delkar 7 A Ring", "7 A Ring")]
    [InlineData("7 A Ring", "7 A Ring")]
    [InlineData("Delkarine 7 A Ring", "Delkarine 7 A Ring")]
    [InlineData("", "")]
    public void TablesDropTheSystemNameThatTheyAlreadyShow(string body, string expected)
    {
        Assert.Equal(expected, new MiningRing { System = "Delkar", Body = body }.DisplayBody);
        Assert.Equal(expected, new MiningSession { System = "Delkar", Ring = body }.DisplayRing);
    }

    [Fact]
    public void ShortNamesAreNotSaved()
    {
        string ring = JsonSerializer.Serialize(new MiningRing { System = "Delkar", Body = "Delkar 7 A Ring" });
        string session = JsonSerializer.Serialize(new MiningSession { System = "Delkar", Ring = "Delkar 7 A Ring" });

        Assert.DoesNotContain("DisplayBody", ring, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DisplayRing", session, StringComparison.OrdinalIgnoreCase);
    }
}
