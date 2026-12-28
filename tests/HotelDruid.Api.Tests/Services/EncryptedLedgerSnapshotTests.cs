using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HotelDruid.Api.Tests.Services;

[Collection(SecurePathCollection.Name)]
public sealed class EncryptedLedgerSnapshotTests
{
    [Fact]
    public async Task Append_after_an_encrypted_snapshot_keeps_the_next_sequence_and_the_new_line()
    {
        using var hotel = new SecurePathHarness();
        await hotel.EnableAsync();

        var date = new DateTime(2026, 11, 28, 0, 0, 0, DateTimeKind.Utc);
        using var repo = new LedgerRepository(hotel.DataRoot, NullLogger<LedgerRepository>.Instance, hotel.Secure);

        var first = await repo.AppendEntryAsync(date, new LedgerEntry { EntryType = "booking_charge", BookingId = "olivia", Amount = 271.46m });
        var second = await repo.AppendEntryAsync(date, new LedgerEntry { EntryType = "booking_charge", BookingId = "olivia", Amount = 271.46m });
        await repo.SaveSnapshotAsync(date, new LedgerSnapshot
        {
            Date = date,
            Timestamp = date,
            SequenceAt = second.Sequence,
            Entries = [first, second],
            TotalDayBalance = 0
        });

        foreach (var leftover in Directory.GetFiles(Path.Combine(hotel.DataRoot, "ledger", "2026", "11", "28"), "_seq_*.json"))
            File.Delete(leftover);

        var snapshotPath = Path.Combine(hotel.DataRoot, "ledger", "2026", "11", "28", "_snapshot.json");
        var stored = await File.ReadAllTextAsync(snapshotPath);
        Assert.False(stored.TrimStart().StartsWith('{'));
        Assert.DoesNotContain("sequenceAt", stored, StringComparison.OrdinalIgnoreCase);

        var next = await repo.AppendEntryAsync(date, new LedgerEntry { EntryType = "booking_payment", BookingId = "olivia", Amount = 40m });
        Assert.Equal(3, next.Sequence);

        var day = await repo.GetConsolidatedAsync(date);
        Assert.Equal(3, day.Count);
        Assert.Contains(day, line => line.Sequence == 3 && line.EntryType == "booking_payment");
        Assert.Contains(day, line => line.BookingId == "olivia" && line.EntryType == "booking_charge");
    }
}
