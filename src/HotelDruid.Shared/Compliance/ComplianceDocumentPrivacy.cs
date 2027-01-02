namespace HotelDruid.Shared.Compliance;

/// <summary>
/// Locates subject data inside a stored compliance document without duplicating personal data.
/// Offsets are character offsets into the payload.
/// </summary>
public sealed class ComplianceDocumentSegment
{
    public List<string> ClientIds { get; set; } = [];
    public int Start { get; set; }
    public int Length { get; set; }

    /// <summary>The regional channel does not provide per-subject mapping; erasure removes the whole document.</summary>
    public bool Opaque { get; set; }
}

/// <summary>Privacy and retention information stored beside a generated compliance document.</summary>
public sealed class ComplianceDocumentPrivacy
{
    /// <summary>Legal hold that prevents GDPR erasure until it expires.</summary>
    public PrivacyRetentionHold? LegalHold { get; set; }

    /// <summary>Last day of retention. Null uses the hotel's general retention cutoff.</summary>
    public DateOnly? DeleteAfter { get; set; }

    public List<ComplianceDocumentSegment> Segments { get; set; } = [];
}
