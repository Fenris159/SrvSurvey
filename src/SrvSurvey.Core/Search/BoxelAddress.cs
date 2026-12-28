using System.Globalization;
using System.Text.RegularExpressions;

namespace SrvSurvey.Core.Search;

public sealed partial record BoxelAddress(
    string Sector,
    string Letters,
    char MassCode,
    int N1,
    int N2,
    long SystemAddress = 0,
    string? PublicName = null
)
{
    public const char MinimumMassCode = 'a';
    public const char MaximumMassCode = 'h';
    private const char DefaultLowMassCode = 'c';

    public string Id => N1 == 0 ? $"{Letters} {MassCode}" : $"{Letters} {MassCode}{N1}";

    public string Prefix => N1 == 0 ? $"{Sector} {Letters} {MassCode}" : $"{Sector} {Letters} {MassCode}{N1}-";

    public string GeneratedName => $"{Prefix}{N2}";

    public string Name => PublicName ?? GeneratedName;

    public int CubeSize => GetCubeSize(MassCode);

    public BoxelAddress Parent
    {
        get
        {
            if (MassCode == MaximumMassCode)
            {
                throw new InvalidOperationException("Mass-code h boxels do not have a supported parent.");
            }

            BoxelCoordinate relative = GetRelativeCoordinates();
            return FromCoordinates(Sector, relative.X / 2, relative.Y / 2, relative.Z / 2, (char)(MassCode + 1));
        }
    }

    public IReadOnlyList<BoxelAddress> Children
    {
        get
        {
            if (MassCode == MinimumMassCode)
            {
                return [];
            }

            BoxelCoordinate relative = GetRelativeCoordinates();
            int x = relative.X * 2;
            int y = relative.Y * 2;
            int z = relative.Z * 2;
            char childMassCode = (char)(MassCode - 1);
            return
            [
                FromCoordinates(Sector, x, y, z, childMassCode),
                FromCoordinates(Sector, x + 1, y, z, childMassCode),
                FromCoordinates(Sector, x, y + 1, z, childMassCode),
                FromCoordinates(Sector, x + 1, y + 1, z, childMassCode),
                FromCoordinates(Sector, x, y, z + 1, childMassCode),
                FromCoordinates(Sector, x + 1, y, z + 1, childMassCode),
                FromCoordinates(Sector, x, y + 1, z + 1, childMassCode),
                FromCoordinates(Sector, x + 1, y + 1, z + 1, childMassCode),
            ];
        }
    }

    public static bool TryParse(string? value, out BoxelAddress? boxel)
    {
        boxel = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string[] storedParts = value.Split('|', 2, StringSplitOptions.TrimEntries);
        long storedAddress = 0L;
        bool hasStoredAddress =
            storedParts.Length == 2
            && long.TryParse(storedParts[1], NumberStyles.None, CultureInfo.InvariantCulture, out storedAddress)
            && storedAddress > 0;
        Match match = BoxelNamePattern().Match(storedParts[0]);
        if (!match.Success)
        {
            return hasStoredAddress && TryFromSystemAddress(storedAddress, storedParts[0], out boxel);
        }

        char massCode = char.ToLowerInvariant(match.Groups[3].Value[0]);
        if (!IsValidMassCode(massCode))
        {
            return false;
        }

        if (!int.TryParse(match.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int firstNumber))
        {
            return false;
        }

        int n1;
        int n2;
        if (match.Groups[5].Success)
        {
            n1 = firstNumber;
            if (!int.TryParse(match.Groups[5].Value, NumberStyles.None, CultureInfo.InvariantCulture, out n2))
            {
                return false;
            }
        }
        else
        {
            n1 = 0;
            n2 = firstNumber;
        }

        boxel = new BoxelAddress(
            match.Groups[1].Value.Trim(),
            match.Groups[2].Value.ToUpperInvariant(),
            massCode,
            n1,
            n2,
            hasStoredAddress ? storedAddress : 0
        );
        return true;
    }

    public static BoxelAddress Parse(string value)
    {
        return TryParse(value, out BoxelAddress? boxel)
            ? boxel!
            : throw new FormatException($"'{value}' is not a generated boxel name.");
    }

    public static bool TryFromSystemAddress(long systemAddress, string? publicName, out BoxelAddress? boxel)
    {
        boxel = null;
        if (systemAddress <= 0)
        {
            return false;
        }

        string? normalizedPublicName = publicName?.Split('|', 2, StringSplitOptions.TrimEntries)[0];
        if (
            TryParse(normalizedPublicName, out BoxelAddress? parsed)
            && parsed is not null
            && BoxelSectorNameResolver.IsValidSectorName(parsed.Sector)
        )
        {
            boxel = parsed with { SystemAddress = systemAddress };
            return true;
        }

        ulong remaining = (ulong)systemAddress;
        int massCodeValue = TakeBits(ref remaining, 3);
        char massCode = (char)(MinimumMassCode + massCodeValue);
        if (!IsValidMassCode(massCode))
        {
            return false;
        }

        int relativeBitCount = MaximumMassCode - massCode;
        int relativeZ = TakeBits(ref remaining, relativeBitCount);
        int sectorZ = TakeBits(ref remaining, 7);
        int relativeY = TakeBits(ref remaining, relativeBitCount);
        int sectorY = TakeBits(ref remaining, 6);
        int relativeX = TakeBits(ref remaining, relativeBitCount);
        int sectorX = TakeBits(ref remaining, 7);
        if (remaining > int.MaxValue)
        {
            return false;
        }

        string? sector = BoxelSectorNameResolver.GetSectorName(sectorX, sectorY, sectorZ);
        if (string.IsNullOrWhiteSpace(sector))
        {
            return false;
        }

        boxel = FromCoordinates(
            sector,
            relativeX,
            relativeY,
            relativeZ,
            massCode,
            new BoxelAddressIdentity((int)remaining, systemAddress, normalizedPublicName?.Trim())
        );
        return true;
    }

    internal static bool TryResolveSearchSystem(string? name, long systemAddress, out BoxelAddress? boxel)
    {
        if (TryParse(name, out boxel) && boxel is not null)
        {
            // Named sectors have their own generated prefixes. Keep that search
            // identity while retaining the authoritative journal/API address.
            boxel = boxel with
            {
                SystemAddress = systemAddress > 0 ? systemAddress : boxel.SystemAddress,
            };
            return true;
        }

        return TryFromSystemAddress(systemAddress, name, out boxel);
    }

    /// <summary>
    /// Returns an authoritative address supplied by the journal or known-system
    /// catalog, or calculates the procedural system address when one is absent.
    /// </summary>
    public bool TryGetSystemAddress(out long systemAddress)
    {
        if (SystemAddress > 0)
        {
            systemAddress = SystemAddress;
            return true;
        }

        return TryEncodeSystemAddress(out systemAddress);
    }

    /// <summary>
    /// Calculates the system address represented by this procedural boxel name.
    /// Hand-authored sector names intentionally remain unsupported until their
    /// region geometry is completed; callers should use a journal or catalog
    /// address for those systems.
    /// </summary>
    public bool TryEncodeSystemAddress(out long systemAddress)
    {
        systemAddress = 0;
        if (!TryBuildPackedAddress(out long address))
        {
            return false;
        }

        if (!IsConsistentEncodedAddress(address))
        {
            return false;
        }

        systemAddress = address;
        return true;
    }

    private bool TryBuildPackedAddress(out long address)
    {
        address = 0;
        if (!CanEncodeSystemAddress())
        {
            return false;
        }

        SectorCoordinate? sectorCoordinates = BoxelSectorNameResolver.GetSectorCoordinates(Sector, MassCode);
        if (!IsValidSectorCoordinate(sectorCoordinates))
        {
            return false;
        }

        SectorCoordinate sector = sectorCoordinates!.Value;
        BoxelCoordinate relative = GetRelativeCoordinates();
        int massCodeValue = MassCode - MinimumMassCode;
        int relativeBitCount = MaximumMassCode - MassCode;
        int relativeLimit = 1 << relativeBitCount;
        if (!IsValidRelativeCoordinate(relative, relativeLimit))
        {
            return false;
        }

        int systemNumberBits = 11 + (massCodeValue * 3);
        ulong systemNumberLimit = 1UL << systemNumberBits;
        if ((ulong)N2 >= systemNumberLimit)
        {
            return false;
        }

        address = PackSystemAddress(sector, relative, massCodeValue, relativeBitCount, systemNumberBits);
        return address > 0;
    }

    private long PackSystemAddress(
        SectorCoordinate sector,
        BoxelCoordinate relative,
        int massCodeValue,
        int relativeBitCount,
        int systemNumberBits
    )
    {
        long address = 0;
        address = BoxelSectorNameResolver.pack_and_shift(address, 0, 9);
        address = BoxelSectorNameResolver.pack_and_shift(address, N2, systemNumberBits);
        address = BoxelSectorNameResolver.pack_and_shift(address, sector.x, 7);
        address = BoxelSectorNameResolver.pack_and_shift(address, relative.X, relativeBitCount);
        address = BoxelSectorNameResolver.pack_and_shift(address, sector.y, 6);
        address = BoxelSectorNameResolver.pack_and_shift(address, relative.Y, relativeBitCount);
        address = BoxelSectorNameResolver.pack_and_shift(address, sector.z, 7);
        address = BoxelSectorNameResolver.pack_and_shift(address, relative.Z, relativeBitCount);
        return BoxelSectorNameResolver.pack_and_shift(address, massCodeValue, 3);
    }

    private bool IsConsistentEncodedAddress(long address)
    {
        return TryFromSystemAddress(address, null, out BoxelAddress? decoded)
            && decoded is not null
            && string.Equals(GeneratedName, decoded.GeneratedName, StringComparison.Ordinal);
    }

    public static bool IsValidMassCode(char massCode)
    {
        return massCode is >= MinimumMassCode and <= MaximumMassCode;
    }

    /// <summary>Returns how far an id64 shifts its system number. All systems in a boxel share the lower bits.</summary>
    internal static int GetSystemNumberShift(char massCode)
    {
        return 44 - 3 * (massCode - MinimumMassCode);
    }

    /// <summary>Splits an id64 into the id64 of its boxel's system 0 and its own system number.</summary>
    internal static (long BoxelAddress, long SystemNumber) SplitSystemAddress(long systemAddress)
    {
        int shift = GetSystemNumberShift((char)(MinimumMassCode + (systemAddress & 7)));
        return (systemAddress & ((1L << shift) - 1), systemAddress >> shift);
    }

    /// <summary>Reads a saved lower mass code, falling back to the default when it is missing or damaged.</summary>
    internal static char ParseLowMassCode(string? text)
    {
        char massCode = string.IsNullOrWhiteSpace(text) ? DefaultLowMassCode : char.ToLowerInvariant(text[0]);
        return IsValidMassCode(massCode) ? massCode : DefaultLowMassCode;
    }

    public static int GetCubeSize(char massCode)
    {
        if (!IsValidMassCode(massCode))
        {
            throw new ArgumentOutOfRangeException(nameof(massCode));
        }

        return (int)Math.Pow(2, massCode - MinimumMassCode) * 10;
    }

    internal IEnumerable<BoxelAddress> EnumerateHierarchy(char lowMassCode)
    {
        yield return this;
        if (MassCode > lowMassCode)
        {
            foreach (BoxelAddress descendant in Children.SelectMany(child => child.EnumerateHierarchy(lowMassCode)))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>
    /// Returns the boxels in a search's scope that <paramref name="recordedPrefixes"/> can describe.
    /// Sector searches register boxels only as they are opened, so previously recorded ones are added.
    /// </summary>
    public static IReadOnlyList<string> GetSearchScope(
        IReadOnlyList<string> registeredPrefixes,
        string? topPrefix,
        char lowMassCode,
        IEnumerable<string> recordedPrefixes
    )
    {
        ArgumentNullException.ThrowIfNull(registeredPrefixes);
        ArgumentNullException.ThrowIfNull(recordedPrefixes);
        if (!TryParse(topPrefix + "0", out BoxelAddress? top) || top!.MassCode != MaximumMassCode)
        {
            return registeredPrefixes;
        }

        string sector = top.Sector + " ";
        return registeredPrefixes
            .Concat(
                recordedPrefixes.Where(prefix =>
                    prefix.StartsWith(sector, StringComparison.Ordinal)
                    && TryParse(prefix + "0", out BoxelAddress? boxel)
                    && boxel!.MassCode >= lowMassCode
                    && top.Contains(boxel)
                )
            )
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    public static int GetTotalChildCount(int massCodeDifference)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(massCodeDifference);

        int total = 0;
        for (int level = massCodeDifference; level >= 0; level--)
        {
            total = checked(total + (int)Math.Pow(8, level));
        }

        return total;
    }

    public BoxelAddress WithSystemNumber(int systemNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(systemNumber);

        BoxelAddress candidate = this with { N2 = systemNumber, SystemAddress = 0, PublicName = null };
        return candidate.TryEncodeSystemAddress(out long systemAddress)
            ? candidate with
            {
                SystemAddress = systemAddress,
            }
            : candidate;
    }

    public bool Contains(BoxelAddress? child)
    {
        if (child is null)
        {
            return false;
        }

        if (string.Equals(Prefix, child.Prefix, StringComparison.Ordinal))
        {
            return true;
        }

        if (child.MassCode >= MassCode)
        {
            return false;
        }

        BoxelAddress candidate = child;
        while (candidate.MassCode < MassCode)
        {
            candidate = candidate.Parent;
            if (string.Equals(Prefix, candidate.Prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public string ToStoredString()
    {
        return SystemAddress > 0 ? $"{Name}|{SystemAddress}" : Name;
    }

    public override string ToString()
    {
        return Name;
    }

    private BoxelCoordinate GetRelativeCoordinates()
    {
        int first = Letters[0] - 'A';
        int second = Letters[1] - 'A';
        int third = Letters[3] - 'A';
        int value = first + (second * 26) + (third * 676) + (N1 * 17576);
        return new BoxelCoordinate(value % 128, value % 16384 / 128, value / 16384);
    }

    private static BoxelAddress FromCoordinates(
        string sector,
        int x,
        int y,
        int z,
        char massCode,
        BoxelAddressIdentity identity = default
    )
    {
        int value = x + (y * 128) + (z * 16384);
        int first = value % 26;
        value = (value - first) / 26;
        int second = value % 26;
        value = (value - second) / 26;
        int third = value % 26;
        value = (value - third) / 26;
        return new BoxelAddress(
            sector,
            $"{(char)(first + 'A')}{(char)(second + 'A')}-{(char)(third + 'A')}",
            massCode,
            value,
            identity.SystemNumber,
            identity.SystemAddress,
            identity.PublicName
        );
    }

    private readonly record struct BoxelAddressIdentity(
        int SystemNumber = 0,
        long SystemAddress = 0,
        string? PublicName = null
    );

    private bool CanEncodeSystemAddress()
    {
        return IsValidMassCode(MassCode)
            && N1 >= 0
            && N2 >= 0
            && !string.IsNullOrEmpty(Letters)
            && Letters.Length == 4
            && Letters[2] == '-'
            && Letters[0] is >= 'A' and <= 'Z'
            && Letters[1] is >= 'A' and <= 'Z'
            && Letters[3] is >= 'A' and <= 'Z'
            && BoxelSectorNameResolver.IsValidSectorName(Sector);
    }

    private static bool IsValidSectorCoordinate(SectorCoordinate? sector)
    {
        return sector is not null
            && sector.Value.x is >= 0 and < 128
            && sector.Value.y is >= 0 and < 64
            && sector.Value.z is >= 0 and < 128;
    }

    private static bool IsValidRelativeCoordinate(BoxelCoordinate relative, int relativeLimit)
    {
        return relative.X is >= 0
            && relative.X < relativeLimit
            && relative.Y is >= 0
            && relative.Y < relativeLimit
            && relative.Z is >= 0
            && relative.Z < relativeLimit;
    }

    private static int TakeBits(ref ulong value, int count)
    {
        if (count == 0)
        {
            return 0;
        }

        ulong mask = (1UL << count) - 1;
        int result = (int)(value & mask);
        value >>= count;
        return result;
    }

    [GeneratedRegex(@"^(.+) (\w\w-\w) (\w)(\d+)-?(\d+)?$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex BoxelNamePattern();

    private readonly record struct BoxelCoordinate(int X, int Y, int Z);
}
