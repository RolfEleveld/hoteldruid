namespace HotelDruid.Shared;

/// <summary>
/// One record on the hotel link. The node that saved it chooses <see cref="TxId"/> and keeps that id when it sends the record again.
/// </summary>
public sealed class LinkEnvelope
{
    public string TxId { get; set; } = "";
    public string Origin { get; set; } = "";
    public long Seq { get; set; }
    public string Kind { get; set; } = "";
    public string? Collection { get; set; }
    public string? DocumentId { get; set; }
    /// <summary>shared, house, or hotel. Shared reaches every subscriber. Hotel reaches only a subscriber that named no buildings.</summary>
    public string Scope { get; set; } = "shared";
    public string? House { get; set; }
    public string? Body { get; set; }
    /// <summary>The name the originating desk filed this document under. Bookings are filed by year.</summary>
    public string? IndexKey { get; set; }
    public string? LedgerDate { get; set; }
    public string? RefOrigin { get; set; }
    public string? RefTx { get; set; }
    public bool? Accepted { get; set; }
    public string? Reason { get; set; }
    public string? WinnerId { get; set; }
    public DateTimeOffset At { get; set; }
}

public sealed class LinkSettings
{
    public bool Enabled { get; set; }
    /// <summary>off, publisher, or subscriber.</summary>
    public string Role { get; set; } = "off";
    public string NodeId { get; set; } = "";
    public string PublisherUrl { get; set; } = "";
    public string Token { get; set; } = "";
    public List<string> Houses { get; set; } = new();
    public int AckTimeoutSeconds { get; set; } = 20;
    public int PollSeconds { get; set; } = 5;
    public int AliveWindowSeconds { get; set; } = 45;
    /// <summary>A subscriber offers the records already on this desk, once, on the next connection.</summary>
    public bool SendHistory { get; set; }
    /// <summary>full or phone. Set on the subscriber. Full keeps every stay for the named buildings. Phone keeps guests, those rooms, stays that have not ended, and the previous guest in each room.</summary>
    public string View { get; set; } = "full";
    /// <summary>This subscriber keeps every building and a copy of the feed, so it can become the publisher.</summary>
    public bool Standby { get; set; }
}

public sealed class LinkPeer
{
    public string NodeId { get; set; } = "";
    public DateTimeOffset LastSeen { get; set; }
    /// <summary>The last sequence this subscriber said it had applied.</summary>
    public long Sequence { get; set; }
    public bool Alive { get; set; }
}

public sealed class LinkConflict
{
    public string TxId { get; set; } = "";
    public string? DocumentId { get; set; }
    public string? Reason { get; set; }
    public string? WinnerId { get; set; }
    public string? Detail { get; set; }
    public DateTimeOffset At { get; set; }
}

public sealed class LinkStatus
{
    public bool Enabled { get; set; }
    public string Role { get; set; } = "off";
    public string NodeId { get; set; } = "";
    public bool Standby { get; set; }
    /// <summary>The publisher sequence this subscriber last heard. A hot standby is caught up when this equals <see cref="Head"/> and <see cref="Cursor"/>.</summary>
    public long UpstreamHead { get; set; }
    /// <summary>live, quiet, down, or waiting. Quiet means the path is up and the last minute carried no records.</summary>
    public string Tone { get; set; } = "down";
    public bool PublisherReachable { get; set; }
    public List<LinkPeer> Subscribers { get; set; } = new();
    public int SentLastMinute { get; set; }
    public int ReceivedLastMinute { get; set; }
    public int Pending { get; set; }
    public long Head { get; set; }
    /// <summary>The sequence this subscriber has applied. On a publisher this is the same as <see cref="Head"/>.</summary>
    public long Cursor { get; set; }
    /// <summary>When this subscriber last received a feed page that contained records for it.</summary>
    public DateTimeOffset? LastDataAt { get; set; }
    /// <summary>True while this subscriber is inside a sync or a background poll.</summary>
    public bool SubscriberBusy { get; set; }
    /// <summary>When the background subscriber loop last finished a poll. The next poll waits <c>PollSeconds</c>.</summary>
    public DateTimeOffset? LastCycleFinishedAt { get; set; }
    public string? LastError { get; set; }
    public List<LinkConflict> Conflicts { get; set; } = new();
    /// <summary>off, sending, or sent. Sending means this desk is still offering records it already had.</summary>
    public string History { get; set; } = "off";
    public int HistoryOffered { get; set; }
}

public sealed class LinkSnapshotPage
{
    public long Head { get; set; }
    public bool Done { get; set; }
    public List<LinkEnvelope> Entries { get; set; } = new();
}

public sealed class LinkKeepList
{
    public List<string> BookingIds { get; set; } = new();
    public List<string> RoomIds { get; set; } = new();
}

public sealed class LinkFeedPage
{
    public long Head { get; set; }
    /// <summary>The feed sequence this page has finished looking through. The subscriber resumes after it.</summary>
    public long Covered { get; set; }
    public List<LinkEnvelope> Entries { get; set; } = new();
}

public sealed class LinkLogLine
{
    public string? Source { get; set; }
    public string? Text { get; set; }
}
