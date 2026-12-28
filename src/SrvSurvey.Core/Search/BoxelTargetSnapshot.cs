using System.Text.Json.Serialization;

namespace SrvSurvey.Core.Search;

/// <summary>
/// The systems a boxel is known to contain. Predicted numbers are sparse, so
/// the boxel's system count alone cannot rebuild them.
/// </summary>
public sealed record BoxelTargetSnapshot
{
    public string Prefix { get; init; } = string.Empty;

    /// <summary>Whether a prediction listed every system, or null when none has arrived yet.</summary>
    public bool? Complete { get; init; }

    [JsonConverter(typeof(SystemNumberListConverter))]
    public IReadOnlyList<int> Predicted { get; init; } = [];

    /// <summary>Systems that were seen or that the commander added, which a prediction cannot remove.</summary>
    [JsonConverter(typeof(SystemNumberListConverter))]
    public IReadOnlyList<int> Observed { get; init; } = [];

    /// <summary>
    /// Last suffixes the commander entered before a prediction arrived. Until then,
    /// every number up to the highest one is expected.
    /// </summary>
    [JsonConverter(typeof(SystemNumberListConverter))]
    public IReadOnlyList<int> Entered { get; init; } = [];

    public IReadOnlyDictionary<int, string> Names { get; init; } = new Dictionary<int, string>();

    /// <summary>The id64 of system number 0, when the prefix alone cannot rebuild it.</summary>
    public long Address { get; init; }

    internal static BoxelTargetSnapshot Create(
        BoxelAddress boxel,
        bool? complete,
        IEnumerable<(BoxelAddress Boxel, bool IsPredicted)> systems
    )
    {
        (BoxelAddress Boxel, bool IsPredicted)[] ordered = systems.OrderBy(system => system.Boxel.N2).ToArray();
        return new BoxelTargetSnapshot
        {
            Prefix = boxel.Prefix,
            Complete = complete,
            Predicted = ordered.Where(system => system.IsPredicted).Select(system => system.Boxel.N2).ToArray(),
            Observed = ordered.Where(system => !system.IsPredicted).Select(system => system.Boxel.N2).ToArray(),
            Names = ordered
                .Where(system => system.Boxel.PublicName is not null)
                .ToDictionary(system => system.Boxel.N2, system => system.Boxel.PublicName!),
            Address = FindAddress(boxel, ordered.Select(system => system.Boxel)),
        };
    }

    internal IEnumerable<BoxelAddress> GetPredicted(BoxelAddress boxel) => Locate(boxel, Predicted);

    internal IEnumerable<BoxelAddress> GetObserved(BoxelAddress boxel) => Locate(boxel, Observed);

    internal IEnumerable<BoxelAddress> GetEntered(BoxelAddress boxel) => Locate(boxel, Entered);

    /// <summary>Returns the reported systems whose id64 puts them at or below the highest entered suffix.</summary>
    internal IEnumerable<BoxelAddress> GetEnteredRange(BoxelAddress boxel, ILookup<long, long> reportedNumbers)
    {
        int last = Entered.Append(-1).Max();
        long address = Locate(boxel, [0]).Single().SystemAddress;
        return Locate(boxel, reportedNumbers[address].Where(number => number <= last).Select(number => (int)number));
    }

    internal bool Contains(int systemNumber) => Predicted.Contains(systemNumber) || Observed.Contains(systemNumber);

    /// <summary>
    /// Counts the known systems that are finished or marked empty. Names outside
    /// the list, such as gaps marked before a prediction, do not count.
    /// </summary>
    internal int CountHandled(IReadOnlySet<string> completedSystems, IReadOnlySet<string> emptySystems)
    {
        return Predicted
            .Concat(Observed)
            .Select(number => Prefix + number)
            .Count(name => completedSystems.Contains(name) || emptySystems.Contains(name));
    }

    private static long FindAddress(BoxelAddress boxel, IEnumerable<BoxelAddress> systems)
    {
        if (boxel.WithSystemNumber(0).SystemAddress > 0)
        {
            return 0;
        }

        int shift = BoxelAddress.GetSystemNumberShift(boxel.MassCode);
        return systems
            .Where(system => system.SystemAddress > 0 && system.SystemAddress >> shift == system.N2)
            .Select(system => system.SystemAddress - ((long)system.N2 << shift))
            .FirstOrDefault();
    }

    private IEnumerable<BoxelAddress> Locate(BoxelAddress boxel, IEnumerable<int> systemNumbers)
    {
        int shift = BoxelAddress.GetSystemNumberShift(boxel.MassCode);
        foreach (int number in systemNumbers)
        {
            BoxelAddress system = boxel.WithSystemNumber(number);
            yield return system with
            {
                SystemAddress =
                    system.SystemAddress == 0 && Address > 0 ? Address + ((long)number << shift) : system.SystemAddress,
                PublicName = Names.GetValueOrDefault(number),
            };
        }
    }
}
