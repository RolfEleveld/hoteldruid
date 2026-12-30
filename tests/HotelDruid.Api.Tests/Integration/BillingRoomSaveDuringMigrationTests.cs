using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class BillingRoomSaveDuringMigrationTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task Room_save_and_room_list_finish_while_printed_invoices_are_migrating()
    {
        var root = Path.Combine(Path.GetTempPath(), "billing-room-migrate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string roomId;
        var store = new FileKeyValueStore(root, NullLogger<FileKeyValueStore>.Instance);
        try
        {
            roomId = await store.CreateAsync("rooms", "room-migrate", new RoomStorageModel { Name = "101", Capacity = 2, Comments = "before" });
            for (var i = 1; i <= 80; i++)
            {
                await store.CreateAsync("bookings", "2026_stay-" + i, new BookingStorageModel
                {
                    Year = 2026,
                    RoomId = roomId,
                    ArrivalDate = new DateOnly(2026, 6, 1),
                    DepartureDate = new DateOnly(2026, 6, 3),
                    Status = "Confirmed",
                    IssuedInvoiceNumber = "2026-" + i.ToString("00000"),
                    TariffTotalPrice = 80
                });
            }
        }
        finally
        {
            store.Dispose();
        }

        var coordinator = new BillingMigrationCoordinator();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataRoot", root);
            builder.ConfigureServices(services => services.AddSingleton(coordinator));
        });

        try
        {
            var client = factory.CreateClient();
            var billing = factory.Services.GetRequiredService<BillingService>();
            await coordinator.Entered.WaitAsync(TimeSpan.FromSeconds(30));

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var clock = Stopwatch.StartNew();
            var put = await client.PutAsJsonAsync("/api/rooms/" + roomId, new RoomDto(roomId, "101", 2, null, null, null, null, null, null, "saved-during-migration", null), deadline.Token);
            var putBody = await put.Content.ReadAsStringAsync(deadline.Token);
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            var saved = JsonSerializer.Deserialize<RoomDto>(putBody, Json);
            Assert.Equal("saved-during-migration", saved?.Comments);

            var list = await client.GetAsync("/api/rooms", deadline.Token);
            var listBody = await list.Content.ReadAsStringAsync(deadline.Token);
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var rooms = JsonSerializer.Deserialize<List<RoomDto>>(listBody, Json);
            Assert.Contains(rooms ?? [], room => room.Id == roomId && room.Comments == "saved-during-migration");

            var again = await client.GetAsync("/api/rooms/" + roomId, deadline.Token);
            var againBody = await again.Content.ReadAsStringAsync(deadline.Token);
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            var read = JsonSerializer.Deserialize<RoomDto>(againBody, Json);
            Assert.Equal("saved-during-migration", read?.Comments);
            clock.Stop();
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), "Room save and room reads took " + clock.ElapsedMilliseconds + " ms while invoice migration was paused.");

            coordinator.Release();
            await billing.RunBackgroundMigrationAsync().WaitAsync(TimeSpan.FromSeconds(60));
            var documents = await billing.ListDocumentsAsync();
            Assert.Equal(80, documents.Count(document => document.State == BillingDocumentState.Issued));
        }
        finally
        {
            coordinator.Release();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Room_save_and_room_list_finish_while_migration_is_in_flight()
    {
        var root = Path.Combine(Path.GetTempPath(), "billing-room-inflight-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string roomId;
        var store = new FileKeyValueStore(root, NullLogger<FileKeyValueStore>.Instance);
        try
        {
            roomId = await store.CreateAsync("rooms", "room-inflight", new RoomStorageModel { Name = "201", Capacity = 2, Comments = "before" });
            for (var room = 2; room <= 20; room++)
                await store.CreateAsync("rooms", "room-inflight-" + room, new RoomStorageModel { Name = room.ToString("000"), Capacity = 2 });

            for (var i = 1; i <= 2500; i++)
            {
                await store.CreateAsync("bookings", "2026_flight-" + i, new BookingStorageModel
                {
                    Year = 2026,
                    RoomId = roomId,
                    ArrivalDate = new DateOnly(2026, 6, 1),
                    DepartureDate = new DateOnly(2026, 6, 3),
                    Status = "Confirmed",
                    IssuedInvoiceNumber = i <= 40 ? "2026-" + i.ToString("00000") : null,
                    TariffTotalPrice = 80
                });
            }
        }
        finally
        {
            store.Dispose();
        }

        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", root));
        try
        {
            var client = factory.CreateClient();
            var billing = factory.Services.GetRequiredService<BillingService>();
            var migration = billing.RunBackgroundMigrationAsync();

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var clock = Stopwatch.StartNew();
            var put = await client.PutAsJsonAsync("/api/rooms/" + roomId, new RoomDto(roomId, "201", 2, null, null, null, null, null, null, "saved-in-flight", null), deadline.Token);
            var putBody = await put.Content.ReadAsStringAsync(deadline.Token);
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            Assert.Equal("saved-in-flight", JsonSerializer.Deserialize<RoomDto>(putBody, Json)?.Comments);

            var list = await client.GetAsync("/api/rooms", deadline.Token);
            var listBody = await list.Content.ReadAsStringAsync(deadline.Token);
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var rooms = JsonSerializer.Deserialize<List<RoomDto>>(listBody, Json);
            Assert.Equal(20, rooms?.Count);
            Assert.Contains(rooms ?? [], room => room.Id == roomId && room.Comments == "saved-in-flight");
            clock.Stop();
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), "Room save and rooms list took " + clock.ElapsedMilliseconds + " ms while invoice migration was in flight.");

            await migration.WaitAsync(TimeSpan.FromSeconds(90));
            var documents = await billing.ListDocumentsAsync();
            Assert.Equal(40, documents.Count(document => document.State == BillingDocumentState.Issued));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
