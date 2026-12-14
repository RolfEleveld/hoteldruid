namespace HotelDruid.Performance;

sealed class DeskTarget
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
}

sealed class MeasureReport
{
    public string TakenAt { get; set; } = "";
    public string Machine { get; set; } = "";
    public List<DeskReport> Desks { get; set; } = [];
    public List<PropagationReport> Propagations { get; set; } = [];
    public List<string> Checks { get; set; } = [];
    public long CatchUpMilliseconds { get; set; } = -1;
    public bool Passed { get; set; } = true;
}

sealed class DeskReport
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Role { get; set; } = "";
    public List<string> Houses { get; set; } = [];
    public List<LookupReport> Lookups { get; set; } = [];
    public List<LookupReport> LookupsAgain { get; set; } = [];
    public List<ChangeReport> Changes { get; set; } = [];
    public List<ScreenReport> Screens { get; set; } = [];
}

sealed class LookupReport
{
    public string Entity { get; set; } = "";
    public string Path { get; set; } = "";
    public int Status { get; set; }
    public long Milliseconds { get; set; }
    public int Count { get; set; }
    public string? Error { get; set; }
}

sealed class ChangeReport
{
    public string Entity { get; set; } = "";
    public string Id { get; set; } = "";
    public string Marker { get; set; } = "";
    public string? RoomId { get; set; }
    public string? House { get; set; }
    public long Milliseconds { get; set; }
    public bool Validated { get; set; }
    public string? Error { get; set; }
}

sealed class ScreenReport
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public long LookupMilliseconds { get; set; }
    public long? ChangeMilliseconds { get; set; }
    public bool? Validated { get; set; }
    public string? Error { get; set; }
}

sealed class PropagationReport
{
    public string Entity { get; set; } = "";
    public string Origin { get; set; } = "";
    public string Destination { get; set; } = "";
    public long Milliseconds { get; set; }
    public bool Validated { get; set; }
    public string? Error { get; set; }
}
