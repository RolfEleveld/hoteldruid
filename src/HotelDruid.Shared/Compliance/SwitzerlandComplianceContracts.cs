using HotelDruid.Shared.Configuration;

namespace HotelDruid.Shared.Compliance;

public sealed class SwitzerlandComplianceSettings
{
    public bool Enabled { get; set; }
    public SwitzerlandMeldescheinSettings Meldeschein { get; set; } = new();
    public SwitzerlandHestaSettings Hesta { get; set; } = new();
    public SwitzerlandQrBillSettings QrBill { get; set; } = new();
    public SwitzerlandKurtaxeSettings Kurtaxe { get; set; } = new();
}

public sealed class SwitzerlandMeldescheinSettings
{
    public bool Enabled { get; set; }
    /// <summary>Cantonal police channel: "zh-kapo", "be-kapo", "ge-police", or "ti-polizia".</summary>
    public string CantonalChannel { get; set; } = "zh-kapo";
    public string? CantonCode { get; set; }
    public string? EstablishmentCode { get; set; }
    public string? AccommodationName { get; set; }
    /// <summary>When false, registers foreign guests only (AIG Art. 16 / VZAE Art. 18); Ticino LEAR requires all guests.</summary>
    public bool IncludeSwissNationals { get; set; }
    public bool DryRun { get; set; } = true;
}

public sealed class SwitzerlandHestaSettings
{
    public bool Enabled { get; set; }
    /// <summary>BFS BUR-Nr. (Betriebs- und Unternehmensregister number).</summary>
    public string? BurNumber { get; set; }
    public string? EstablishmentName { get; set; }
    public string? CantonCode { get; set; }
    public int AvailableRooms { get; set; }
    public int AvailableBeds { get; set; }
    public bool DryRun { get; set; } = true;
}

public sealed class SwitzerlandQrBillSettings
{
    public bool Enabled { get; set; }
    /// <summary>Swiss QR-IBAN (IID 30000-31999) or standard CH/LI IBAN.</summary>
    public string? QrIban { get; set; }
    public string? CreditorName { get; set; }
    /// <summary>Structured address street name (mandatory under SIX SPS v2.3 from 21 Nov 2025).</summary>
    public string? CreditorStreet { get; set; }
    public string? CreditorBuildingNumber { get; set; }
    public string? CreditorPostalCode { get; set; }
    public string? CreditorTown { get; set; }
    public string CreditorCountry { get; set; } = "CH";
    public string Currency { get; set; } = "CHF";
    /// <summary>Optional Swiss UID-MWST number (e.g. CHE-123.456.789 MWST).</summary>
    public string? VatUid { get; set; }
    public bool DryRun { get; set; } = true;
}

public sealed class SwitzerlandKurtaxeSettings
{
    public bool Enabled { get; set; }
    /// <summary>Runtime rate table key: "zurich-citytax", "geneva-taxe-sejour", "lucerne-kurtaxe", or "custom".</summary>
    public string MunicipalityProfile { get; set; } = "zurich-citytax";
    public string? MunicipalityName { get; set; }
    public string? CantonCode { get; set; }
    public string? EstablishmentCategory { get; set; } = "hotel";
    public string? AccountReference { get; set; }
    public string Currency { get; set; } = "CHF";
    public bool DryRun { get; set; } = true;
}

public static class SwitzerlandComplianceRegistration
{
    public const string CountryCode = "CH";
    public const string PackId = "compliance-ch";
    public const string AssemblyFileName = "HotelDruid.Compliance.Switzerland.dll";
    public const string FactoryTypeName = "HotelDruid.Compliance.Switzerland.SwitzerlandCompliancePackFactory";

    public const string MeldescheinObligationId = "meldeschein-ch";
    public const string HestaObligationId = "hesta-ch";
    public const string QrBillObligationId = "qrbill-ch";
    public const string KurtaxeObligationId = "kurtaxe-ch";

    public static bool IsPackEnabled(SystemConfiguration? config)
        => config?.Compliance?.Switzerland?.Enabled == true
           && string.Equals(config.CountryCode?.Trim(), CountryCode, StringComparison.OrdinalIgnoreCase);

    public static string? ValidateSettings(string? hotelCountryCode, SwitzerlandComplianceSettings? settings)
    {
        if (settings is null || !settings.Enabled)
            return null;

        if (!string.Equals(hotelCountryCode?.Trim(), CountryCode, StringComparison.OrdinalIgnoreCase))
            return "Switzerland compliance pack can only be enabled when Hotel CountryCode is 'CH'.";

        if (settings.Meldeschein.Enabled)
        {
            var err = ValidateMeldeschein(settings.Meldeschein);
            if (err is not null) return err;
        }
        if (settings.Hesta.Enabled)
        {
            var err = ValidateHesta(settings.Hesta);
            if (err is not null) return err;
        }
        if (settings.QrBill.Enabled)
        {
            var err = ValidateQrBill(settings.QrBill);
            if (err is not null) return err;
        }
        if (settings.Kurtaxe.Enabled)
        {
            var err = ValidateKurtaxe(settings.Kurtaxe);
            if (err is not null) return err;
        }

        return null;
    }

    public static string? ValidateMeldeschein(SwitzerlandMeldescheinSettings? s)
    {
        if (s is null || !s.Enabled) return null;
        if (string.IsNullOrWhiteSpace(s.CantonCode) || s.CantonCode.Trim().Length != 2)
            return "Swiss Meldeschein requires a 2-letter CantonCode (e.g. ZH, BE, GE, TI).";
        if (string.IsNullOrWhiteSpace(s.EstablishmentCode))
            return "Swiss Meldeschein requires EstablishmentCode.";
        if (string.IsNullOrWhiteSpace(s.AccommodationName))
            return "Swiss Meldeschein requires AccommodationName.";
        return null;
    }

    public static string? ValidateHesta(SwitzerlandHestaSettings? s)
    {
        if (s is null || !s.Enabled) return null;
        if (string.IsNullOrWhiteSpace(s.BurNumber))
            return "BFS HESTA requires the establishment's BUR-Nr. (BurNumber).";
        if (string.IsNullOrWhiteSpace(s.EstablishmentName))
            return "BFS HESTA requires EstablishmentName.";
        if (s.AvailableRooms <= 0 || s.AvailableBeds <= 0)
            return "BFS HESTA requires AvailableRooms and AvailableBeds greater than 0.";
        return null;
    }

    public static string? ValidateQrBill(SwitzerlandQrBillSettings? s)
    {
        if (s is null || !s.Enabled) return null;
        if (string.IsNullOrWhiteSpace(s.QrIban))
            return "Swiss QR-bill requires QrIban (CH/LI IBAN or QR-IBAN).";
        var iban = s.QrIban.Replace(" ", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        if (iban.Length != 21 || !(iban.StartsWith("CH", StringComparison.Ordinal) || iban.StartsWith("LI", StringComparison.Ordinal)))
            return "Swiss QR-bill QrIban must be a 21-character CH or LI IBAN.";
        if (string.IsNullOrWhiteSpace(s.CreditorName)
            || string.IsNullOrWhiteSpace(s.CreditorStreet)
            || string.IsNullOrWhiteSpace(s.CreditorPostalCode)
            || string.IsNullOrWhiteSpace(s.CreditorTown))
            return "Swiss QR-bill requires a structured creditor address (CreditorName, CreditorStreet, CreditorPostalCode, CreditorTown) per SIX SPS v2.3.";
        var ccy = s.Currency?.Trim().ToUpperInvariant();
        if (ccy != "CHF" && ccy != "EUR")
            return "Swiss QR-bill Currency must be 'CHF' or 'EUR'.";
        return null;
    }

    public static string? ValidateKurtaxe(SwitzerlandKurtaxeSettings? s)
    {
        if (s is null || !s.Enabled) return null;
        if (string.IsNullOrWhiteSpace(s.MunicipalityProfile))
            return "Swiss Kurtaxe / Beherbergungsabgabe requires MunicipalityProfile.";
        if (string.IsNullOrWhiteSpace(s.MunicipalityName))
            return "Swiss Kurtaxe / Beherbergungsabgabe requires MunicipalityName.";
        return null;
    }
}
