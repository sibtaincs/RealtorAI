namespace RealEstateAI.Api.Services;

public record NearbyFacilityDto(
    string Category,
    string Name,
    string Address,
    double DistanceKm,
    double? Lat = null,
    double? Lon = null);

public class NearbyService
{
    private sealed record Facility(string Category, string Name, string Address, double Lat, double Lon);

    private static readonly Dictionary<string, List<Facility>> Cities = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Lahore"] = new List<Facility>
        {
            new("School", "DHA Phase 6 Primary School", "DHA Phase 6, Lahore", 31.485, 74.385),
            new("School", "Gulberg Primary School", "Gulberg, Lahore", 31.50, 74.42),
            new("Hospital", "Shaukat Khanum Hospital", "DHA Phase 6, Lahore", 31.49, 74.39),
            new("Hospital", "Lahore General Hospital", "Gulberg, Lahore", 31.51, 74.41),
            new("Mall", "Dover Mall", "Lahore", 31.52, 74.36),
            new("Restaurant", "Bundu Khan Chicken", "Gulberg, Lahore", 31.50, 74.40),
            new("Transport", "DHA Phase 6 Metro Bus Stop", "Lahore", 31.47, 74.38)
        },
        ["Karachi"] = new List<Facility>
        {
            new("School", "DHA City Secondary School", "DHA City, Karachi", 24.81, 67.03),
            new("Hospital", "Jinnah Postgraduate Medical Centre", "Gulshan-e-Iqbal, Karachi", 24.85, 67.06),
            new("Mall", "Atrium Mall", "Clifton, Karachi", 24.82, 67.04),
            new("Restaurant", "Karachi Restaurant", "Gulshan-e-Iqbal, Karachi", 24.84, 67.05),
            new("Transport", "DHA City Bus Stop", "DHA City, Karachi", 24.80, 67.02)
        },
        ["Islamabad"] = new List<Facility>
        {
            new("School", "DHA Phase 2 School", "DHA Phase 2, Islamabad", 33.70, 73.05),
            new("Hospital", "Pakistan Institute of Medical Sciences", "Gulzar-e-Hilal, Islamabad", 33.72, 73.06),
            new("Mall", "Centrum Mall", "F-7, Islamabad", 33.69, 73.04),
            new("Restaurant", "Marina Restaurant", "F-8, Islamabad", 33.70, 73.07),
            new("Transport", "DHA Phase 2 Metro Bus Stop", "Islamabad", 33.71, 73.05)
        }
    };

    public List<NearbyFacilityDto> GetNearby(string city, double lat, double lng)
    {
        if (Cities.TryGetValue(city, out var facilities) is false || facilities.Count == 0)
            return new List<NearbyFacilityDto>();

        return facilities
            .Select(f => new NearbyFacilityDto(f.Category, f.Name, f.Address, Distance(f.Lat, f.Lon, lat, lng), f.Lat, f.Lon))
            .OrderBy(f => f.DistanceKm)
            .ToList();
    }

    private static double Distance(double lat2, double lng2, double lat1, double lng1)
    {
        var dLat = (lat2 - lat1) * Math.PI / 180.0;
        var dLng = (lng2 - lng1) * Math.PI / 180.0;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        var c = 2 * Math.Asin(Math.Min(1.0, Math.Sqrt(a)));
        return 6371 * c;
    }
}
