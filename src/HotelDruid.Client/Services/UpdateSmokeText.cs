namespace HotelDruid.Client.Services;

public static class UpdateSmokeText
{
    public static string Format(
        string? detail,
        string healthOkFormat,
        string statusMismatchFormat,
        string healthStatusFormat,
        string noAnswerText)
    {
        if (string.IsNullOrWhiteSpace(detail))
            return "";

        var text = detail.Trim();
        try
        {
            const string healthOk = "health ok, build ";
            if (text.StartsWith(healthOk, StringComparison.OrdinalIgnoreCase))
                return string.Format(healthOkFormat, text[healthOk.Length..]);

            const string statusPrefix = "/api/status reported ";
            const string statusMiddle = ", expected ";
            if (text.StartsWith(statusPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var rest = text[statusPrefix.Length..];
                var split = rest.IndexOf(statusMiddle, StringComparison.OrdinalIgnoreCase);
                if (split >= 0)
                {
                    return string.Format(
                        statusMismatchFormat,
                        rest[..split],
                        rest[(split + statusMiddle.Length)..]);
                }
            }

            const string healthReturned = "/health returned ";
            if (text.StartsWith(healthReturned, StringComparison.OrdinalIgnoreCase))
                return string.Format(healthStatusFormat, text[healthReturned.Length..]);

            if (string.Equals(text, "The house did not answer.", StringComparison.OrdinalIgnoreCase))
                return noAnswerText;
        }
        catch (FormatException)
        {
        }

        return text;
    }
}
