using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Tests.Search;

public sealed class BoxelAddressTests
{
    [Theory]
    [InlineData("Praea Euq IL-P c5-19", "Praea Euq IL-P c5-", 'c', 5, 19)]
    [InlineData("Praea Euq GG-Y e1", "Praea Euq GG-Y e", 'e', 0, 1)]
    [InlineData("Wregoe BU-Y b2-0", "Wregoe BU-Y b2-", 'b', 2, 0)]
    public void ParseMatchesLegacyGeneratedNameRules(string name, string prefix, char massCode, int n1, int n2)
    {
        var boxel = BoxelAddress.Parse(name);

        Assert.Equal(prefix, boxel.Prefix);
        Assert.Equal(massCode, boxel.MassCode);
        Assert.Equal(n1, boxel.N1);
        Assert.Equal(n2, boxel.N2);
        Assert.Equal(name, boxel.Name);
    }

    [Fact]
    public void StoredAddressRoundTripsWithoutChangingLegacyShape()
    {
        const string stored = "Praea Euq IL-P c5-19|84456510258";

        var boxel = BoxelAddress.Parse(stored);

        Assert.Equal(84456510258, boxel.SystemAddress);
        Assert.Equal(stored, boxel.ToStoredString());
    }

    [Fact]
    public void StoredHandAuthoredAddressRoundTripsWithoutLosingItsGeometry()
    {
        const string stored = "Sol|10477373803";

        var boxel = BoxelAddress.Parse(stored);

        Assert.Equal("Sol", boxel.Name);
        Assert.Equal(10477373803, boxel.SystemAddress);
        Assert.NotEqual("Sol", boxel.GeneratedName);
        Assert.Equal(stored, boxel.ToStoredString());
    }

    [Theory]
    [InlineData(685451322393, "Wregoe BU-Y b2-0")]
    [InlineData(1184840454858, "Synuefe NL-N c23-4")]
    [InlineData(9420415411, "Pyraea Euq ZK-P d5-0")]
    public void SystemAddressDecodesGeneratedBoxelGeometry(long systemAddress, string expectedName)
    {
        bool decoded = BoxelAddress.TryFromSystemAddress(systemAddress, null, out BoxelAddress? boxel);

        Assert.True(decoded);
        Assert.Equal(expectedName, boxel?.GeneratedName);
        Assert.Equal(systemAddress, boxel?.SystemAddress);
        Assert.NotNull(boxel);
        Assert.True(boxel.TryEncodeSystemAddress(out long encoded));
        Assert.Equal(systemAddress, encoded);
    }

    [Theory]
    [InlineData('a')]
    [InlineData('b')]
    [InlineData('c')]
    [InlineData('d')]
    [InlineData('e')]
    [InlineData('f')]
    [InlineData('g')]
    [InlineData('h')]
    public void ProceduralAddressRoundTripsEveryMassCode(char massCode)
    {
        var original = BoxelAddress.Parse($"Wregoe AA-A {massCode}0");

        Assert.True(original.TryEncodeSystemAddress(out long address));
        Assert.True(BoxelAddress.TryFromSystemAddress(address, null, out BoxelAddress? decoded));
        Assert.Equal(original.GeneratedName, decoded?.GeneratedName);
    }

    [Fact]
    public void MassCodeHRetainsItsThirtyTwoBitSystemNumber()
    {
        var original = BoxelAddress.Parse("Wregoe AA-A h2147483647");

        Assert.True(original.TryEncodeSystemAddress(out long address));
        Assert.True(BoxelAddress.TryFromSystemAddress(address, null, out BoxelAddress? decoded));
        Assert.Equal(original.GeneratedName, decoded?.GeneratedName);
    }

    [Fact]
    public void UnsupportedSectorAddressFailsDecodingWithoutThrowing()
    {
        Assert.False(BoxelAddress.TryFromSystemAddress(365480737, null, out BoxelAddress? boxel));
        Assert.Null(boxel);
    }

    [Fact]
    public void UnresolvableSectorKeepsItsNameWithoutInventingAMinimumAddress()
    {
        BoxelAddress minimum = BoxelAddress.Parse("Wrdgeaia AA-A b7").WithSystemNumber(0);

        Assert.Equal("Wrdgeaia AA-A b0", minimum.Name);
        Assert.Equal(0, minimum.SystemAddress);
        Assert.False(minimum.TryEncodeSystemAddress(out long address));
        Assert.Equal(0, address);
    }

    [Fact]
    public void ReportedNamedSectorKeepsItsAuthoritativeAddressAndEncodesItsMinimum()
    {
        Assert.True(
            BoxelAddress.TryFromSystemAddress(1458107814642, "Col 285 Sector VF-E c12-5", out BoxelAddress? boxel)
        );
        Assert.NotNull(boxel);
        Assert.Equal("Col 285 Sector VF-E c12-5", boxel.Name);
        Assert.Equal(1458107814642, boxel.SystemAddress);

        Assert.Equal(83718279922, boxel.WithSystemNumber(0).SystemAddress);
    }

    [Fact]
    public void WithSystemNumberPopulatesTheProceduralAddress()
    {
        BoxelAddress system = BoxelAddress.Parse("Wregoe BU-Y b2-0").WithSystemNumber(7);

        Assert.True(system.SystemAddress > 0);
        Assert.True(BoxelAddress.TryFromSystemAddress(system.SystemAddress, null, out BoxelAddress? decoded));
        Assert.Equal(system.GeneratedName, decoded?.GeneratedName);
    }

    [Fact]
    public void KnownHandAuthoredSystemKeepsItsAuthoritativeAddress()
    {
        var system = BoxelAddress.Parse("Sol|10477373803");

        Assert.True(system.TryGetSystemAddress(out long address));
        Assert.Equal(10477373803, address);
        Assert.True(system.TryEncodeSystemAddress(out long encoded));
        Assert.Equal(address, encoded);
    }

    [Fact]
    public void UnsupportedHandAuthoredSectorFailsEncodingWithoutThrowing()
    {
        var system = new BoxelAddress("Col 173 Sector", "JX-K", 'b', 24, 0);

        Assert.False(system.TryEncodeSystemAddress(out long address));
        Assert.Equal(0, address);
    }

    [Fact]
    public void OutOfRangeSystemNumberFailsEncodingWithoutTruncation()
    {
        var system = BoxelAddress.Parse("Wregoe AA-A a2048");

        Assert.False(system.TryEncodeSystemAddress(out long address));
        Assert.Equal(0, address);
    }

    [Fact]
    public void SystemAddressPreservesHandAuthoredPublicName()
    {
        bool decoded = BoxelAddress.TryFromSystemAddress(10477373803, "Sol", out BoxelAddress? boxel);

        Assert.True(decoded);
        Assert.Equal("Sol", boxel?.Name);
        Assert.NotEqual("Sol", boxel?.GeneratedName);
        Assert.Equal(10477373803, boxel?.SystemAddress);
    }

    [Fact]
    public void SystemAddressDecodesGeneratedShapedHandAuthoredSectorName()
    {
        const string publicName = "Col 173 Sector JX-K b24-0";

        bool decoded = BoxelAddress.TryFromSystemAddress(684107179361, publicName, out BoxelAddress? boxel);

        Assert.True(decoded);
        Assert.Equal(publicName, boxel?.Name);
        Assert.NotEqual(publicName, boxel?.GeneratedName);
        Assert.NotEqual("Col 173 Sector", boxel?.Sector);
    }

    [Fact]
    public void SearchScopeAddsRecordedBoxelsOnlyToSectorSearches()
    {
        var top = BoxelAddress.Parse("Dryio Flyuae AA-A h0");
        BoxelAddress child = top.Children[3];
        string[] recorded = [top.Prefix, child.Prefix, child.Children[0].Prefix, "Dryio Flyuae ??", "Praea Euq AA-A g"];

        Assert.Equal([top.Prefix, child.Prefix], BoxelAddress.GetSearchScope([top.Prefix], top.Prefix, 'g', recorded));
        Assert.Equal([child.Prefix], BoxelAddress.GetSearchScope([child.Prefix], child.Prefix, 'f', recorded));
        Assert.Empty(BoxelAddress.GetSearchScope([], null, 'c', recorded));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sol")]
    [InlineData("Praea Euq IL-P z5-19")]
    [InlineData("Praea Euq IL-P c")]
    public void ParseRejectsNonGeneratedOrInvalidNames(string value)
    {
        Assert.False(BoxelAddress.TryParse(value, out _));
    }

    [Fact]
    public void ParentChildrenAndContainmentMatchLegacyGeometry()
    {
        var boxel = BoxelAddress.Parse("Praea Euq IL-P c5-19");
        BoxelAddress parent = boxel.Parent;

        Assert.Equal("Praea Euq RS-U d2-0", parent.Name);
        Assert.Equal(8, parent.Children.Count);
        Assert.Equal("Praea Euq IL-P c5-0", parent.Children[0].Name);
        Assert.True(parent.Contains(boxel));
        Assert.False(boxel.Contains(parent));
    }

    [Theory]
    [InlineData('a', 10)]
    [InlineData('c', 40)]
    [InlineData('h', 1280)]
    public void CubeSizeMatchesLegacyMassCodes(char massCode, int size)
    {
        Assert.Equal(size, BoxelAddress.GetCubeSize(massCode));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 9)]
    [InlineData(2, 73)]
    public void TotalChildCountIncludesEveryLevel(int difference, int count)
    {
        Assert.Equal(count, BoxelAddress.GetTotalChildCount(difference));
    }
}
