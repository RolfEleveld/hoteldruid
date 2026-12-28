namespace HotelDruid.Api.Services;

/// <summary>
/// Receives formatted system events. Production writes through ILogger, and
/// tests can substitute a capturing sink on platforms without Windows Event Log.
/// </summary>
public interface ISystemEventSink
{
    void Write(LogLevel level, int eventId, string formattedEvent);
}

/// <summary>
/// Default sink that keeps events in the host logger. The JSON payload is the
/// SIEM record; Windows Event Log collectors can ingest the same console or
/// file output on Windows hosts.
/// </summary>
public sealed class LoggerSystemEventSink : ISystemEventSink
{
    private readonly ILogger<WindowsEventLogger> _logger;

    public LoggerSystemEventSink(ILogger<WindowsEventLogger> logger)
    {
        _logger = logger;
    }

    public void Write(LogLevel level, int eventId, string formattedEvent)
    {
        _logger.Log(level, new EventId(eventId), "{Message}", formattedEvent);
    }
}
