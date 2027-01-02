using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Spain;

public static class SpainComplianceFields
{
    public const string SecondSurname = "es.hospedajes.secondSurname";
    public const string DocumentSupportNumber = "es.hospedajes.documentSupportNumber";
    public const string StreetAddress = "es.hospedajes.streetAddress";
    public const string PostalCode = "es.hospedajes.postalCode";
    public const string ContactPhoneOrEmail = "es.hospedajes.contact";
    public const string PaymentMethod = "es.hospedajes.paymentMethod";
    public const string ContractReference = "es.hospedajes.contractRef";
    public const string MinorKinship = "es.hospedajes.minorKinship";
    public const string TouristTaxExemptionCode = "es.touristTax.exemptionCode";

    public static readonly IReadOnlyList<ComplianceFieldRequirement> HospedajesGuestFields =
    [
        new("LastName", "guest", "First surname (Primer apellido)", "Mandatory under RD 933/2021 Anexo I.", true),
        new(SecondSurname, "guest", "Second surname (Segundo apellido)", "Mandatory for Spanish nationals under RD 933/2021 Anexo I.", false, "García"),
        new("FirstName", "guest", "First name (Nombre)", "Mandatory under RD 933/2021 Anexo I.", true),
        new("Gender", "guest", "Sex (H / M / O)", "Mandatory under RD 933/2021 Anexo I.", true, "H"),
        new("DateOfBirth", "guest", "Date of birth", "Mandatory under RD 933/2021 Anexo I.", true),
        new("Nationality", "guest", "Nationality (ISO-3 / ISO-2)", "Mandatory under RD 933/2021 Anexo I.", true, "ESP"),
        new("DocumentType", "guest", "Document type (NIF / NIE / PAS / OTRO)", "Mandatory for guests aged >= 14 under RD 933/2021.", true, "PAS"),
        new("DocumentNumber", "guest", "Document number", "Mandatory for guests aged >= 14 under RD 933/2021.", true),
        new(DocumentSupportNumber, "guest", "Document support number (Número de soporte)", "Mandatory for Spanish DNI/TIE cards under RD 933/2021.", false, "AAA123456"),
        new(StreetAddress, "guest", "Residence street address", "Mandatory under RD 933/2021 Anexo I.", true, "Calle Mayor 10"),
        new(PostalCode, "guest", "Residence postal code", "Mandatory under RD 933/2021 Anexo I.", true, "28013"),
        new("City", "guest", "Residence city / municipality", "Mandatory under RD 933/2021 Anexo I.", true, "Madrid"),
        new("Nation", "guest", "Residence country", "Mandatory under RD 933/2021 Anexo I.", true, "ES"),
        new(ContactPhoneOrEmail, "guest", "Telephone or email", "At least one contact detail (phone or email) is required by RD 933/2021.", true, "guest@example.es"),
        new(PaymentMethod, "guest", "Payment method (EFECT/TARJT/PLATF/TRANS/MOVIL/TREG/DESTI/OTRO)", "Contract payment type required by RD 933/2021 Anexo I.", true, "TARJT"),
        new(ContractReference, "guest", "Contract reference", "Optional override; defaults to BookingId.", false),
        new(MinorKinship, "guest", "Kinship for minors (<14)", "Required for accompanying minors under 14 (e.g. HI for child).", false, "HI")
    ];

    public static readonly IReadOnlyList<ComplianceFieldRequirement> IneEohGuestFields =
    [
        new("Nation", "guest", "Country of residence", "Used for INE EOH arrivals and overnight stays by origin.", true, "ES"),
        new("Region", "guest", "Autonomous community / province (Spanish residents)", "Used for domestic breakdown in INE EOH.", false, "Cataluña")
    ];

    public static readonly IReadOnlyList<ComplianceFieldRequirement> TouristTaxGuestFields =
    [
        new(TouristTaxExemptionCode, "guest", "Regional tourist tax exemption code", "Optional exemption code (e.g. MENOR16 for Catalonia IEET / Balearic ITS under-16 exemption).", false, "MENOR16")
    ];

    public static string? GetBag(ComplianceGuestSnapshot guest, string key)
        => guest.ComplianceFields is not null
           && guest.ComplianceFields.TryGetValue(key, out var val)
           && !string.IsNullOrWhiteSpace(val)
            ? val.Trim()
            : null;
}
