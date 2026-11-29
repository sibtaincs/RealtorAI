namespace RealEstateAI.Api.Models;

public class PropertyListing
{
    public int Id { get; set; }

    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    // Price in PKR. For rentals this is the monthly rent.
    public decimal Price { get; set; }

    // Types are admin-managed master data, stored as their value string.
    public string Type { get; set; } = "House";
    public string ListingType { get; set; } = "Sale";
    public ListingStatus Status { get; set; } = ListingStatus.Active;

    public string City { get; set; } = string.Empty;
    public string Locality { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public double Latitude { get; set; }
    public double Longitude { get; set; }

    public int? Bedrooms { get; set; }
    public int? Bathrooms { get; set; }
    public int? AreaMarla { get; set; }
    public int? AreaSqFt { get; set; }

    public string? PlotNumber { get; set; }
    public bool IsReadyForPossession { get; set; }
    public bool InstallmentAvailable { get; set; }
    public string? Flooring { get; set; }
    public string? ElectricityBackup { get; set; }
    public string? View { get; set; }
    public int? BuiltInYear { get; set; }
    public int? ParkingSpaces { get; set; }
    public int? Floors { get; set; }
    public string? AmenitiesJson { get; set; }
    public bool IsGym { get; set; }
    public bool IsSwimmingPool { get; set; }
    public bool IsSauna { get; set; }
    public bool IsJacuzzi { get; set; }
    public bool IsBbq { get; set; }
    public bool IsKidsPlayArea { get; set; }
    public bool IsPrayerRoom { get; set; }
    public bool IsServantQuarters { get; set; }
    public bool IsPetsAllowed { get; set; }
    public bool IsIntercom { get; set; }
    public bool IsElevator { get; set; }
    public bool IsPowerBackup { get; set; }
    public string? ContactEmail { get; set; }
    public string? ContactMobile { get; set; }
    public string? ContactLandline { get; set; }
    public string? ContactWhatsapp { get; set; }

    // Property metadata (Zameen parity).
    public string? FurnishingStatus { get; set; }
    public string? OccupancyStatus { get; set; }
    public string? OwnershipStatus { get; set; }
    public string? CompletionStatus { get; set; }
    public bool IsExactLocation { get; set; }
    public bool HidePrice { get; set; }
    public string? RentFrequency { get; set; }
    public string? ReferenceId { get; set; }
    public int? InstallmentsRemaining { get; set; }
    public decimal? MonthlyInstallment { get; set; }

    // Tiered pricing (rental tiers like Superhot / Titanium Plus).
    public string? Tier { get; set; }
    public decimal? TierPrice { get; set; }

    // JSON array of image URLs to keep the schema simple for MVP.
    public string? ImageUrlsJson { get; set; }

    // JSON array of video URLs (property tours).
    public string? VideoUrlsJson { get; set; }

    // JSON array of floor plan image URLs.
    public string? FloorPlanUrlsJson { get; set; }

    public bool IsFeatured { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public string? AgentId { get; set; }
    public ApplicationUser? Agent { get; set; }

    public ICollection<Lead> Leads { get; set; } = new List<Lead>();
}
