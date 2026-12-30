using System.Reflection;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services.ExportImport;
using HotelDruid.Shared;
using Xunit;

namespace HotelDruid.Api.Tests.Unit.ExportImport;

/// <summary>
/// The stored booking and the desk booking are not the same object.
/// A checkout date is stored and must survive export. Open due is calculated
/// for the desk from the ledger, so it stays off the stored booking and the export.
/// </summary>
public class BookingStorageModelParityTests
{
    [Fact]
    [Fact]
    public void Party_roles_survive_the_canonical_booking_round_trip()
    {
        var mapper = new CanonicalMapper(LoggingHelper.CreateLogger<CanonicalMapper>());
        var booking = new BookingDto(
            Id: "b-parties",
            Year: 2026,
            ClientId: "guest",
            RoomId: "r1",
            ArrivalDate: new DateOnly(2026, 8, 1),
            DepartureDate: new DateOnly(2026, 8, 3),
            BillingParties: [new BookingPartyDto(BookingPartyRole.Payer, null, "company-1")],
            DefaultBillingPayerId: "company-1");

        var back = Assert.Single(mapper.FromCanonicalBookings(mapper.ToCanonicalBookings([booking])));
        var party = Assert.Single(back.BillingParties!);
        Assert.Equal(BookingPartyRole.Payer, party.Role);
        Assert.Equal("company-1", party.PayerId);
        Assert.Equal("company-1", back.DefaultBillingPayerId);
    }

    [Fact]
    public void OpenDue_StaysOffTheStoredBooking_AndOffTheExport()
    {
        Assert.Null(typeof(BookingStorageModel).GetProperty(nameof(BookingDto.OpenDue)));

        var mapper = new CanonicalMapper(LoggingHelper.CreateLogger<CanonicalMapper>());
        var booking = new BookingDto(
            Id: "b1",
            Year: 2026,
            ClientId: "c1",
            RoomId: "r1",
            ArrivalDate: new DateOnly(2026, 8, 1),
            DepartureDate: new DateOnly(2026, 8, 5),
            Status: "CheckedIn",
            ActualArrivalDate: new DateOnly(2026, 8, 1),
            ActualGuestCount: 2,
            PrepaidAmount: 50.0,
            ActualDepartureDate: new DateOnly(2026, 8, 4),
            OpenDue: 40m);

        var canonical = mapper.ToCanonicalBookings([booking]);
        var row = Assert.Single(canonical.Rows);

        Assert.DoesNotContain(canonical.Columns, column => column.Name is "open_due" or "openDue");
        Assert.False(row.ContainsKey("open_due"));
        Assert.False(row.ContainsKey("openDue"));
        Assert.Equal("2026-08-04", row["actual_departure_date"]);
        Assert.Equal(50.0, row["prepaid_amount"]);

        var roundTripped = Assert.Single(mapper.FromCanonicalBookings(canonical));
        Assert.Null(roundTripped.OpenDue);
        Assert.Equal(booking.ActualDepartureDate, roundTripped.ActualDepartureDate);
        Assert.Equal(booking.PrepaidAmount, roundTripped.PrepaidAmount);
    }

    [Fact]
    public void A_private_guest_is_the_booker_and_a_company_booker_is_kept()
    {
        var mapper = new CanonicalMapper(LoggingHelper.CreateLogger<CanonicalMapper>());
        var guest = new BookingDto(Id: "b1", Year: 2026, ClientId: "klara", RoomId: "101", BookerId: null);
        var company = new BookingDto(Id: "b2", Year: 2026, ClientId: "klara", RoomId: "102", BookerId: "hofmann-gmbh");

        var canonical = mapper.ToCanonicalBookings([guest, company]);
        Assert.Null(canonical.Rows[0]["booker_id"]);
        Assert.Equal("hofmann-gmbh", canonical.Rows[1]["booker_id"]);

        var back = mapper.FromCanonicalBookings(canonical);
        Assert.Null(back[0].BookerId);
        Assert.Equal("klara", back[0].ClientId);
        Assert.Equal("hofmann-gmbh", back[1].BookerId);
        Assert.Equal("klara", back[1].ClientId);
    }

    [Fact]
    public void ClosureCategory_RoundTripsThroughCanonicalBookings()
    {
        var mapper = new CanonicalMapper(LoggingHelper.CreateLogger<CanonicalMapper>());
        var booking = new BookingDto(
            Id: "m1",
            Year: 2026,
            ClientId: "crew",
            RoomId: "101",
            ArrivalDate: new DateOnly(2026, 9, 1),
            DepartureDate: new DateOnly(2026, 9, 4),
            Status: "Maintenance",
            Notes: "Rewire the floor",
            ClosureCategory: "Renovation");

        var canonical = mapper.ToCanonicalBookings([booking]);
        Assert.Equal("Renovation", canonical.Rows[0]["closure_category"]);
        var back = Assert.Single(mapper.FromCanonicalBookings(canonical));
        Assert.Equal("Renovation", back.ClosureCategory);
        Assert.Equal("Rewire the floor", back.Notes);
    }

    [Fact]
    public void ToCanonicalBookings_IncludesActualDepartureDate()
    {
        var mapper = new CanonicalMapper(LoggingHelper.CreateLogger<CanonicalMapper>());
        var booking = new BookingDto(
            Id: "b1",
            Year: 2026,
            ClientId: "c1",
            RoomId: "r1",
            ArrivalDate: new DateOnly(2026, 8, 1),
            DepartureDate: new DateOnly(2026, 8, 5),
            Status: "CheckedOut",
            Notes: null,
            ActualArrivalDate: new DateOnly(2026, 8, 1),
            ActualGuestCount: 2,
            PrepaidAmount: 50.0,
            ActualDepartureDate: new DateOnly(2026, 8, 4));

        var canonical = mapper.ToCanonicalBookings(new[] { booking });

        Assert.Equal("2026-08-04", canonical.Rows[0]["actual_departure_date"]);
        Assert.Contains(canonical.Columns, c => c.Name == "actual_departure_date");
    }

    [Fact]
    public void CanonicalBookings_RoundTrip_PreservesActualDepartureDate()
    {
        var mapper = new CanonicalMapper(LoggingHelper.CreateLogger<CanonicalMapper>());
        var booking = new BookingDto(
            Id: "b1",
            Year: 2026,
            ClientId: "c1",
            RoomId: "r1",
            ArrivalDate: new DateOnly(2026, 8, 1),
            DepartureDate: new DateOnly(2026, 8, 5),
            Status: "CheckedOut",
            Notes: "n",
            ActualArrivalDate: new DateOnly(2026, 8, 1),
            ActualGuestCount: 2,
            PrepaidAmount: 50.0,
            ActualDepartureDate: new DateOnly(2026, 8, 4));

        var roundTripped = mapper.FromCanonicalBookings(mapper.ToCanonicalBookings(new[] { booking }));

        Assert.Single(roundTripped);
        Assert.Equal(booking.ActualDepartureDate, roundTripped[0].ActualDepartureDate);
    }

    [Fact]
    public void FromCanonicalBookings_MissingActualDepartureDate_RemainsNull()
    {
        var mapper = new CanonicalMapper(LoggingHelper.CreateLogger<CanonicalMapper>());
        var legacy = new CanonicalData(
            TableName: "bookings",
            RowCount: 1,
            Rows: new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["id"] = "b1",
                    ["year"] = 2024,
                    ["client_id"] = "c1",
                    ["arrival_date"] = "2024-08-01",
                    ["departure_date"] = "2024-08-05"
                }
            },
            Columns: new List<ColumnDefinition>());

        var result = mapper.FromCanonicalBookings(legacy);

        Assert.Single(result);
        Assert.Null(result[0].ActualDepartureDate);
    }
}
