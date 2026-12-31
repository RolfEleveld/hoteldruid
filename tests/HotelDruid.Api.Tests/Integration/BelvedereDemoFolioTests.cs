using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Api.Services;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
            var today = new DateOnly(2026, 6, 15);
            ScenarioWriter.Write(root, new ScenarioRequest(
                today.AddYears(-1),
                today.AddMonths(2),
                20,
                0.67,
                20261114,
                today));

            await using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseSetting("DataRoot", root);
                    builder.ConfigureTestServices(services =>
                    {
                        services.RemoveAll<IBillingClock>();
                        services.AddSingleton<IBillingClock>(new FixedBillingClock(today.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc)));
                    });
                });
            var client = factory.CreateClient();
            var configResponse = await client.GetAsync("/api/system/configuration");
            var config = configResponse.IsSuccessStatusCode
                ? await configResponse.Content.ReadFromJsonAsync<SystemConfiguration>(Json) ?? new SystemConfiguration()
                : new SystemConfiguration { DefaultCurrency = "EUR" };
            config.TimeZoneId = "UTC";
            var save = await client.PutAsJsonAsync("/api/system/configuration", config);
            save.EnsureSuccessStatusCode();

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
