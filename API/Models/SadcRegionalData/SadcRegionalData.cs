namespace SadcOms.API.Models.SadcRegionalData
{
    /// <summary>
    /// SADC (Southern African Development Community) regional validation.
    /// Enforces ISO 3166-1 alpha-2 country codes and ISO 4217 currency pairings.
    /// CMA (Common Monetary Area): ZAR is legal tender in ZA, NA, LS, SZ.
    /// </summary>
    public static class SadcRegionalData
    {
        // Maps each SADC country code to its accepted currency codes.
        // CMA members (NA, LS, SZ) may use both their local currency AND ZAR.
        public static readonly IReadOnlyDictionary<string, string[]> CountryCurrencyMap =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                // Core SADC members
                ["ZA"] = ["ZAR"],                    // South Africa — South African Rand
                ["BW"] = ["BWP"],                    // Botswana — Pula
                ["ZW"] = ["ZWL", "USD", "ZAR"],      // Zimbabwe — multiple due to hyperinflation history
                ["MZ"] = ["MZN"],                    // Mozambique — Metical
                ["ZM"] = ["ZMW"],                    // Zambia — Kwacha
                ["MW"] = ["MWK"],                    // Malawi — Kwacha
                ["TZ"] = ["TZS"],                    // Tanzania — Shilling
                ["MG"] = ["MGA"],                    // Madagascar — Ariary
                ["AO"] = ["AOA"],                    // Angola — Kwanza
                ["CD"] = ["CDF"],                    // DRC — Congolese Franc
                ["BI"] = ["BIF"],                    // Burundi — Franc
                ["KM"] = ["KMF"],                    // Comoros — Franc
                ["SC"] = ["SCR"],                    // Seychelles — Rupee
                ["MU"] = ["MUR"],                    // Mauritius — Rupee

                // Common Monetary Area (CMA) — local currency OR ZAR accepted
                ["NA"] = ["NAD", "ZAR"],             // Namibia — Dollar (pegged 1:1 to ZAR)
                ["LS"] = ["LSL", "ZAR"],             // Lesotho — Loti (pegged 1:1 to ZAR)
                ["SZ"] = ["SZL", "ZAR"],             // Eswatini — Lilangeni (pegged 1:1 to ZAR)
            };

        // CMA currencies pegged 1:1 to ZAR
        public static readonly IReadOnlySet<string> CmaCurrencies =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ZAR", "NAD", "LSL", "SZL" };

        public static readonly IReadOnlySet<string> SadcCountryCodes =
            new HashSet<string>(CountryCurrencyMap.Keys, StringComparer.OrdinalIgnoreCase);

        /// <summary>Returns true if the currency is valid for the given country.</summary>
        public static bool IsValidPairing(string countryCode, string currencyCode)
        {
            if (!CountryCurrencyMap.TryGetValue(countryCode, out var currencies))
                return false;
            return currencies.Contains(currencyCode, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Returns the default/primary currency for a country.</summary>
        public static string? GetDefaultCurrency(string countryCode) =>
            CountryCurrencyMap.TryGetValue(countryCode, out var currencies) ? currencies[0] : null;

        /// <summary>Returns accepted currencies for a country, or empty array.</summary>
        public static string[] GetAcceptedCurrencies(string countryCode) =>
            CountryCurrencyMap.TryGetValue(countryCode, out var c) ? c : [];
    }
}
