namespace SrvSurvey.Core.Navigation;

/// <summary>Rhino cockpit offsets and rig proximity from legacy PR #1055.</summary>
public static class SurfaceMiningGeometry
{
    public const double PickupDistanceMeters = 5;

    /// <summary>
    /// How far a tracked rig may be from the Rhino when its pickup is reported. NHOE verifies pickups within
    /// 30 m, and the marker and the last status position can each be a few metres out.
    /// </summary>
    public const double PickupReachMeters = 40;
    public const double ExclusionDistanceMeters = 78;
    public const double RigRadiusMeters = ExclusionDistanceMeters;
    public const double ResourceRadiusMeters = 70;
    public const double RigWarningDistanceMeters = 4_000;

    /// <summary>Elite destroys a deployed rig once the Rhino is farther away than this.</summary>
    public const double RigLossDistanceMeters = 4_500;

    public static SurfaceCoordinate VehicleCenter(SurfaceCoordinate cockpit, double heading, double radius) =>
        OffsetBehind(cockpit, heading, radius, 4);

    public static SurfaceCoordinate DeployedRig(SurfaceCoordinate cockpit, double heading, double radius) =>
        OffsetBehind(cockpit, heading, radius, 7);

    private static SurfaceCoordinate OffsetBehind(
        SurfaceCoordinate origin,
        double heading,
        double radius,
        double meters
    )
    {
        if (!double.IsFinite(radius) || radius <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(radius));
        }

        if (!double.IsFinite(heading))
        {
            throw new ArgumentOutOfRangeException(nameof(heading));
        }

        double latitude = origin.Latitude * Math.PI / 180;
        double longitude = origin.Longitude * Math.PI / 180;
        double bearing = (heading + 180) * Math.PI / 180;
        double angle = meters / radius;
        double resultLatitude = Math.Asin(
            Math.Clamp(
                Math.Sin(latitude) * Math.Cos(angle) + Math.Cos(latitude) * Math.Sin(angle) * Math.Cos(bearing),
                -1,
                1
            )
        );
        double resultLongitude =
            longitude
            + Math.Atan2(
                Math.Sin(bearing) * Math.Sin(angle) * Math.Cos(latitude),
                Math.Cos(angle) - Math.Sin(latitude) * Math.Sin(resultLatitude)
            );
        return new SurfaceCoordinate(
            resultLatitude * 180 / Math.PI,
            SurfaceNavigation.NormalizeDegrees(resultLongitude * 180 / Math.PI + 180) - 180
        );
    }
}
