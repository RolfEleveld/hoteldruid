using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class BelvedereDemoFolioTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Fresh_Belvedere_in_house_folios_have_room_revenue_and_only_their_own_lines()
    {
        var root = Path.Combine(Path.GetTempPath(), "belvedere-folio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            ScenarioWriter.Write(root, new ScenarioRequest(
                today.AddYears(-1),
                today.AddMonths(2),
                20,
                0.67,
                20261114));

            await using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder => builder.UseSetting("DataRoot", root));
            var client = factory.CreateClient();

            var stays = await client.GetFromJsonAsync<List<Stay>>("/api/bookings/stays", Json) ?? [];
            Assert.NotEmpty(stays);

            foreach (var stay in stays.Take(8))
            {
                var finance = await client.GetFromJsonAsync<Finance>(
                    $"/api/bookings/{stay.Year}/{stay.Id}/finance", Json);
                Assert.NotNull(finance);
                Assert.True(finance!.StayTotal > 0, $"{stay.Id} has no room revenue.");

                var transactions = await client.GetFromJsonAsync<List<Tx>>(
                    $"/api/bookings/{stay.Year}/{stay.Id}/transactions", Json) ?? [];
                Assert.All(transactions, row => Assert.Equal(stay.Id, row.BookingId));
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private sealed class Stay
    {
        public string? Id { get; set; }
        public int Year { get; set; }
    }

    private sealed class Finance
    {
        public decimal StayTotal { get; set; }
        public decimal TotalDue { get; set; }
    }

    private sealed class Tx
    {
        public string? BookingId { get; set; }
    }
}
