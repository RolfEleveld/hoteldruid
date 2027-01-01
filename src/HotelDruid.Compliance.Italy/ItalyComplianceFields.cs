using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Italy;

/// <summary>
/// Canonical field keys stored in ClientStorageModel.ComplianceFields for Italy obligations.
/// Core guest fields (LastName, FirstName, Gender, DateOfBirth, BirthRegion, DocumentNumber, Nation, Region, City)
/// are reused directly without duplication.
/// </summary>
public static class ItalyComplianceFields
{
    public const string GuestRole = "it.alloggiati.guestRole";
    public const string BirthPlaceCode = "it.alloggiati.birthPlaceCode";
    public const string BirthNationCode = "it.alloggiati.birthNationCode";
    public const string CitizenshipCode = "it.alloggiati.citizenshipCode";
    public const string DocumentTypeCode = "it.alloggiati.documentTypeCode";
    public const string DocumentIssuePlaceCode = "it.alloggiati.documentIssuePlaceCode";
    public const string ResidenceStateCode = "it.istat.residenceStateCode";
    public const string ResidenceMunicipalityCode = "it.istat.residenceMunicipalityCode";
    public const string TourismType = "it.istat.tourismType";
    public const string Transport = "it.istat.transport";
    public const string CityTaxExemptionCode = "it.cityTax.exemptionCode";

    public const string ItalyStateCode = "100000100";

    public static readonly IReadOnlyList<ComplianceFieldRequirement> AlloggiatiGuestFields =
    [
        new("LastName", "guest", "Last name (Cognome)", "Guest surname (max 50 chars).", true),
        new("FirstName", "guest", "First name (Nome)", "Guest given name (max 30 chars).", true),
        new("Gender", "guest", "Gender (Sesso)", "M (1) or F (2).", true, "M / F"),
        new("DateOfBirth", "guest", "Date of birth (Data di nascita)", "Guest birth date.", true, "yyyy-MM-dd"),
        new(GuestRole, "guest", "Alloggiati guest role (Tipo alloggiato)", "16=Single, 17=Family head, 18=Group head, 19=Family member, 20=Group member.", true, "16|17|18|19|20", StoredInComplianceBag: true),
        new(BirthNationCode, "guest", "Birth state code (Stato di nascita)", "9-digit Polizia di Stato / ISTAT state code (100000100 = Italy).", true, "9 digits", StoredInComplianceBag: true),
        new(BirthPlaceCode, "guest", "Birth municipality code (Comune di nascita)", "9-digit ISTAT code required when born in Italy (100000100).", false, "9 digits (if Italy)", StoredInComplianceBag: true),
        new("BirthRegion", "guest", "Birth province (Provincia di nascita)", "2-letter Italian province code required when born in Italy (e.g. MI, RM).", false, "2 letters (if Italy)"),
        new(CitizenshipCode, "guest", "Citizenship code (Cittadinanza)", "9-digit Polizia di Stato / ISTAT citizenship code.", true, "9 digits", StoredInComplianceBag: true),
        new(DocumentTypeCode, "guest", "Document type code (Tipo documento)", "5-char Alloggiati code (e.g. IDENT, PASOR, PATEN); required for roles 16, 17, 18.", false, "5 chars", StoredInComplianceBag: true),
        new("DocumentNumber", "guest", "Document number (Numero documento)", "Identity document number (max 20 chars); required for roles 16, 17, 18.", false, "alphanumeric"),
        new(DocumentIssuePlaceCode, "guest", "Document issue place code (Luogo rilascio)", "9-digit Alloggiati municipality/state code; required for roles 16, 17, 18.", false, "9 digits", StoredInComplianceBag: true)
    ];

    public static readonly IReadOnlyList<ComplianceFieldRequirement> IstatGuestFields =
    [
        new(GuestRole, "guest", "Guest role (Tipo alloggiato)", "16=Single, 17=Family head, 18=Group head, 19=Family member, 20=Group member.", true, "16|17|18|19|20", StoredInComplianceBag: true),
        new("Gender", "guest", "Gender (Sesso)", "M or F for ISTAT demographic breakdown.", true, "M / F"),
        new("DateOfBirth", "guest", "Date of birth", "Required for ISTAT / Ross1000 arrival record.", true, "yyyy-MM-dd"),
        new(CitizenshipCode, "guest", "Citizenship code", "9-digit Polizia di Stato / ISTAT citizenship code.", true, "9 digits", StoredInComplianceBag: true),
        new("Nation", "guest", "Country of residence", "Guest country of residence for origin statistics.", true, "ISO-2 or state code"),
        new(ResidenceStateCode, "guest", "Residence state code (Stato residenza)", "9-digit state code; derived automatically only for residents of Italy.", false, "9 digits", StoredInComplianceBag: true),
        new(ResidenceMunicipalityCode, "guest", "Residence municipality code (Luogo residenza)", "9-digit municipality code required for Italian residents.", false, "9 digits (if Italy)", StoredInComplianceBag: true),
        new(TourismType, "guest", "Type of tourism (Tipo turismo)", "Ross1000 tourism type, for example Culturale or Congressuale/Affari.", true, "Culturale | Balneare | Congressuale/Affari | Fieristico | Sportivo/Fitness | Scolastico | Religioso | Sociale | Parchi Tematici | Termale/Trattamenti salute | Enogastronomico | Cicloturismo | Escursionistico/Naturalistico | Altro motivo | Non specificato", StoredInComplianceBag: true),
        new(Transport, "guest", "Means of transport (Mezzo trasporto)", "Ross1000 means of transport, for example Auto or Treno.", true, "Auto | Aereo | Treno | Pullman | Caravan/Autocaravan | Barca/Nave/Traghetto | Moto | Bicicletta | A piedi | Altro mezzo | Non Specificato", StoredInComplianceBag: true),
        new(BirthNationCode, "guest", "Birth state code (Stato di nascita)", "Optional 9-digit Polizia di Stato / ISTAT state code.", false, "9 digits", StoredInComplianceBag: true),
        new(BirthPlaceCode, "guest", "Birth municipality code (Comune di nascita)", "Optional 9-digit code for guests born in Italy.", false, "9 digits (if Italy)", StoredInComplianceBag: true)
    ];

    public static readonly IReadOnlyList<ComplianceFieldRequirement> CityTaxGuestFields =
    [
        new(CityTaxExemptionCode, "guest", "City tax exemption code (Esenzione imposta di soggiorno)", "Optional municipal exemption code (e.g. MINORE, RESIDENTE, DISABILE). Leave blank if taxable.", false, "Municipal code", StoredInComplianceBag: true)
    ];

    public static string? GetBag(ComplianceGuestSnapshot guest, string key)
        => guest.ComplianceFields.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val)
            ? val.Trim()
            : null;
}
