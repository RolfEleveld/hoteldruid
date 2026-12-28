namespace HotelDruid.Shared;

public record RoomPerformanceRoomDto(
    string Id,
    string Name,
    string? HouseNumber,
    string? FloorNumber,
    int Capacity,
    string? HasBeds,
    string? Condition,
    decimal Occupancy,
    decimal Revenue);

public record RoomPerformanceKpiDto(
    decimal Revenue,
    decimal Occupancy,
    decimal Adr,
    decimal RevPar,
    int OccupiedNights,
    int MaintenanceNights,
    int RenovationNights,
    int IssueNights,
    int VacantNights,
    int SellableNights,
    decimal? DbI,
    decimal? DbII,
    decimal? Margin);

public record RoomPerformanceBucketDto(
    DateOnly Start,
    DateOnly End,
    string Label,
    int OccupiedNights,
    int MaintenanceNights,
    int RenovationNights,
    int IssueNights,
    int VacantNights,
    decimal Revenue,
    decimal Occupancy,
    decimal? DbI,
    decimal? DbII);

public record RoomPerformanceComparisonDto(
    string RoomId,
    string RoomName,
    string? HouseNumber,
    string? FloorNumber,
    int OccupiedNights,
    int MaintenanceNights,
    int RenovationNights,
    int IssueNights,
    int VacantNights,
    decimal Revenue,
    decimal Occupancy,
    decimal Adr,
    decimal RevPar,
    decimal? DbI,
    decimal? DbII);

public record RoomPerformanceStayDto(
    string BookingId,
    string RoomId,
    string RoomName,
    DateOnly Arrival,
    DateOnly Departure,
    string Kind,
    string? Status,
    string? ClosureCategory,
    string? Notes,
    decimal Revenue,
    decimal? DbI,
    decimal? DbII,
    bool MissingTariff);

public record RoomPerformanceTimelineDto(
    DateOnly From,
    DateOnly To,
    string Granularity,
    bool IncludesFinancials,
    IReadOnlyList<string> Buildings,
    IReadOnlyList<string> Floors,
    IReadOnlyList<RoomPerformanceRoomDto> Rooms,
    RoomPerformanceKpiDto Kpis,
    IReadOnlyList<RoomPerformanceBucketDto> Buckets,
    IReadOnlyList<RoomPerformanceComparisonDto> Comparison,
    IReadOnlyList<RoomPerformanceStayDto> Stays);
