using System.Text.Json;
using System.Text.Json.Serialization;

namespace SrvSurvey.Core.Search;

public interface IGalaxySearchRuntime : IDisposable
{
    string? Search(long boxelAddress, string originName);
}

public sealed record GalaxySearchHit(string Name, long SystemAddress, double Distance)
{
    public long Sequence => BoxelAddress.SplitSystemAddress(SystemAddress).SystemNumber;
    public char MassCode => (char)(BoxelAddress.MinimumMassCode + (SystemAddress & 7));
}

public sealed record GalaxySearchResult(
    IReadOnlyList<GalaxySearchHit> Systems,
    bool Incomplete,
    GalaxySearch.Scan? Continuation = null
);

public sealed class GalaxySearch(Func<IGalaxySearchRuntime> openRuntime, TimeProvider? clock = null)
{
    public const int Limit = 500;
    public const int PageSize = 10;

    public GalaxySearch()
        : this(() => new NativePegeRuntime()) { }

    public static int Radius(char massCode, bool expanded = false) =>
        (expanded ? 12 : 5) * BoxelAddress.GetCubeSize(massCode);

    public Task<GalaxySearchResult?> FindAsync(
        string name,
        GalacticCoordinate? position,
        char massCode,
        CancellationToken cancellationToken,
        bool expanded = false,
        IProgress<IReadOnlyList<GalaxySearchHit>>? progress = null
    ) =>
        new Scan(
            openRuntime,
            clock ?? TimeProvider.System,
            name,
            position,
            massCode,
            Radius(massCode, expanded)
        ).ContinueAsync(cancellationToken, progress);

    public sealed class Scan(
        Func<IGalaxySearchRuntime> openRuntime,
        TimeProvider clock,
        string name,
        GalacticCoordinate? position,
        char massCode,
        int radius
    )
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
        };

        private readonly List<GalaxySearchHit> confirmed = [];
        private readonly PriorityQueue<GalaxySearchHit, (double Distance, long Address)> candidates = new();
        private GalacticCoordinate? origin = position;
        private (long Address, double Minimum)[]? boxels;
        private int next;
        private bool incomplete;

        public Task<GalaxySearchResult?> ContinueAsync(
            CancellationToken cancellationToken,
            IProgress<IReadOnlyList<GalaxySearchHit>>? progress = null
        )
        {
            Task<GalaxySearchResult?> scan = Task.Run(() => Find(cancellationToken, progress), cancellationToken);
            // PEGE finishes its current boxel in the worker. Observe any late failure after the UI cancels.
            _ = scan.ContinueWith(
                static failed => _ = failed.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );
            return scan.WaitAsync(cancellationToken);
        }

        private GalaxySearchResult? Find(
            CancellationToken cancellationToken,
            IProgress<IReadOnlyList<GalaxySearchHit>>? progress
        )
        {
            long start = clock.GetTimestamp();
            using IGalaxySearchRuntime runtime = openRuntime();
            origin ??= Query(runtime, 0, name).System?.Position;
            if (origin is not { } center)
            {
                return null;
            }

            boxels ??= NearbyBoxels(center).ToArray();
            while (next < boxels.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (long address, double minimum) = boxels[next];
                PublishBefore(minimum, progress);
                if (confirmed.Count == Limit)
                {
                    break;
                }
                if (clock.GetElapsedTime(start) >= TimeSpan.FromSeconds(30))
                {
                    return new GalaxySearchResult(confirmed.ToArray(), incomplete, this);
                }

                Consider(Query(runtime, address, string.Empty), address, center);
                next++;
            }
            cancellationToken.ThrowIfCancellationRequested();
            PublishBefore(double.PositiveInfinity, progress);
            return new GalaxySearchResult(confirmed.ToArray(), incomplete);
        }

        private void Consider(Placement placement, long address, GalacticCoordinate center)
        {
            if (!placement.Complete && placement.System?.SystemAddress != address)
            {
                incomplete = true;
            }
            else if (placement.System is { } first)
            {
                double distance = center.DistanceTo(first.Position);
                if (distance <= radius)
                {
                    var hit = new GalaxySearchHit(first.Name, first.SystemAddress, distance);
                    candidates.Enqueue(hit, (distance, hit.SystemAddress));
                }
            }
        }

        // An unvisited boxel can still win a distance tie, so only publish strictly closer systems.
        private void PublishBefore(double minimum, IProgress<IReadOnlyList<GalaxySearchHit>>? progress)
        {
            while (
                confirmed.Count < Limit && candidates.TryPeek(out GalaxySearchHit? hit, out _) && hit.Distance < minimum
            )
            {
                confirmed.Add(candidates.Dequeue());
                if (confirmed.Count % PageSize == 0)
                {
                    progress?.Report(confirmed.ToArray());
                }
            }
        }

        private IEnumerable<(long Address, double Minimum)> NearbyBoxels(GalacticCoordinate center)
        {
            int mass = massCode - BoxelAddress.MinimumMassCode;
            int width = BoxelAddress.GetCubeSize(massCode);
            int reach = radius / width;
            List<(long Index, double Squared)> xs = Axis(center.X + 49985, 14);
            List<(long Index, double Squared)> ys = Axis(center.Y + 40985, 13);
            List<(long Index, double Squared)> zs = Axis(center.Z + 24105, 14);
            return from x in xs
                from y in ys
                from z in zs
                let address = (x.Index << (30 - 2 * mass)) | (y.Index << (17 - mass)) | (z.Index << 3) | (long)mass
                where address > 0
                let distance = Math.Sqrt(x.Squared + y.Squared + z.Squared)
                where distance <= radius
                orderby distance
                select (address, distance);

            List<(long Index, double Squared)> Axis(double coordinate, int bits)
            {
                int cellIndex = (int)Math.Floor(coordinate / width);
                var cells = new List<(long, double)>();
                int end = Math.Min(cellIndex + reach, (1 << (bits - mass)) - 1);
                for (int index = Math.Max(0, cellIndex - reach); index <= end; index++)
                {
                    double delta = coordinate - Math.Clamp(coordinate, index * width, (index + 1) * width);
                    cells.Add((index, delta * delta));
                }
                return cells;
            }
        }

        private static Placement Query(IGalaxySearchRuntime runtime, long address, string name) =>
            JsonSerializer.Deserialize<Placement>(
                runtime.Search(address, name) ?? throw new InvalidDataException(),
                JsonOptions
            ) ?? throw new InvalidDataException();

        private sealed record Placement(bool Complete, StarSystemReference? System);
    }
}
