namespace HotelDruid.Manager;

public static class CliArgs
{
    public static string? Option(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == name)
                return args[i + 1];
        }
        return null;
    }

    public static bool HasFlag(string[] args, string name)
    {
        foreach (var arg in args)
        {
            if (arg == name)
                return true;
        }
        return false;
    }

    public static (string Command, string? House) Parse(string[] args)
    {
        var positional = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "--root" or "--url" or "--token" or "--property" or "--batch-size" or "--resume-token" or "--subscription" or "--delivery" or "--limit" or "--country" or "--as-of" or "--date")
            {
                i++;
                continue;
            }

            if (args[i].StartsWith("--", StringComparison.Ordinal))
                continue;

            positional.Add(args[i]);
        }

        var command = positional.Count > 0 ? positional[0] : "tick";
        var house = positional.Count > 1 ? positional[1] : null;
        return (command, house);
    }
}
