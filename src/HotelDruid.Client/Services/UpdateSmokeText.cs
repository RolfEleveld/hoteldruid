namespace HotelDruid.Client.Services;

public static class UpdateSmokeText
{
    public static string Format(
        string? detail,
        string healthOkFormat,
        string statusMismatchFormat,
        string healthStatusFormat,
        string noAnswerText,
        string noPreviousBuildText)
    {
        if (string.IsNullOrWhiteSpace(detail))
            return "";

        var text = detail.Trim();
        try
        {
            const string healthOk = "health ok, build ";
            if (text.StartsWith(healthOk, StringComparison.OrdinalIgnoreCase))
            {
                if (!HasPlaceholders(healthOkFormat, 1))
                    return text;
                return string.Format(healthOkFormat, text[healthOk.Length..]);
            }

            const string statusPrefix = "/api/status reported ";
            const string statusMiddle = ", expected ";
            if (text.StartsWith(statusPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var rest = text[statusPrefix.Length..];
                var split = rest.IndexOf(statusMiddle, StringComparison.OrdinalIgnoreCase);
                if (split >= 0)
                {
                    if (!HasPlaceholders(statusMismatchFormat, 2))
                        return text;
                    return string.Format(
                        statusMismatchFormat,
                        rest[..split],
                        rest[(split + statusMiddle.Length)..]);
                }
            }

            const string healthReturned = "/health returned ";
            if (text.StartsWith(healthReturned, StringComparison.OrdinalIgnoreCase))
            {
                if (!HasPlaceholders(healthStatusFormat, 1))
                    return text;
                return string.Format(healthStatusFormat, text[healthReturned.Length..]);
            }

            if (string.Equals(text, "The house did not answer.", StringComparison.OrdinalIgnoreCase))
                return noAnswerText;

            if (text.EndsWith("has no previous build to roll back to.", StringComparison.OrdinalIgnoreCase))
                return string.IsNullOrWhiteSpace(noPreviousBuildText) ? text : noPreviousBuildText;
        }
        catch (FormatException)
        {
        }

        return text;
    }

    private static bool HasPlaceholders(string format, int count)
    {
        if (string.IsNullOrEmpty(format))
            return false;
        for (var index = 0; index < count; index++)
        {
            if (!format.Contains("{" + index + "}", StringComparison.Ordinal)
                && !format.Contains("{" + index + ":", StringComparison.Ordinal))
                return false;
        }
        return true;
    }
}
