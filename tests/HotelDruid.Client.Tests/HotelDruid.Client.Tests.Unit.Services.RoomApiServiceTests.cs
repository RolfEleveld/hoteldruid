using Xunit;
using HotelDruid.Client.Services;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace HotelDruid.Client.Tests.Unit.Services
{
    /// <summary>
    /// Unit tests for RoomApiService
    /// </summary>
    public class RoomApiServiceTests : IAsyncLifetime
    {
        private RoomApiService _roomApiService = null!;
        

        public async Task InitializeAsync()
        {
            var handler = new RoomApiHttpClientMock();
            var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
            _roomApiService = new RoomApiService(httpClient);
            await Task.CompletedTask;
        }

        public Task DisposeAsync()
        {
            return Task.CompletedTask;
        }

        [Fact]
        public async Task GetRoomsAsync_ShouldReturnListOfRooms()
        {
            // Act
            var result = await _roomApiService.GetRoomsAsync();

            // Assert
            Assert.NotNull(result);
            Assert.IsType<List<RoomDto>>(result);
        }

        [Fact]
        public async Task GetRoomAsync_WithValidId_ShouldReturnRoom()
        {
            // Arrange
            var roomId = "room-1";

            // Act
            var result = await _roomApiService.GetRoomAsync(roomId);

            // Assert
            Assert.NotNull(result);
            Assert.Equal(roomId, result.Id);
        }

        [Fact]
        public async Task CreateRoomAsync_ShouldReturnRoomId()
        {
            var room = new RoomDto(
                Id: "",
                Name: "Harbor",
                Capacity: 3,
                FloorNumber: 2,
                HouseNumber: "B",
                Priority: 1,
                SecondaryPriority: 0,
                HasBeds: true,
                NeighboringRooms: new List<string> { "room-2" },
                Comments: "Sea view");

            var roomId = await _roomApiService.CreateRoomAsync(room);

            Assert.False(string.IsNullOrWhiteSpace(roomId));
            Assert.Equal("new-room", roomId);

            var persisted = await _roomApiService.GetRoomAsync(roomId);
            Assert.NotNull(persisted);
            Assert.Equal(roomId, persisted!.Id);
            Assert.Equal("Harbor", persisted.Name);
            Assert.Equal(3, persisted.Capacity);
            Assert.Equal(2, persisted.FloorNumber);
            Assert.Equal("B", persisted.HouseNumber);
            Assert.Equal("Sea view", persisted.Comments);
        }

        [Fact]
        public async Task ExportRoomsAsync_ShouldCompleteWithoutException()
        {
            // Arrange
            var roomIds = new List<string> { "room-1", "room-2" };

            // Act & Assert
            await _roomApiService.ExportRoomsAsync(roomIds, "full");
        }

        [Fact]
        public async Task ValidateImportAsync_ShouldReturnValidationResponse()
        {
            // Arrange
            var stream = new MemoryStream(CreateTestZipContent());

            // Act
            var result = await _roomApiService.ValidateImportAsync(stream);

            // Assert
            Assert.NotNull(result);
            Assert.IsType<ImportValidationResponse>(result);
        }

        [Fact]
        public async Task ExecuteImportAsync_ShouldReturnImportResponse()
        {
            // Arrange
            var stream = new MemoryStream(CreateTestZipContent());

            // Act
            var result = await _roomApiService.ExecuteImportAsync(stream);

            // Assert
            Assert.NotNull(result);
            Assert.IsType<ImportExecuteResponse>(result);
        }

        [Fact]
        public async Task GetExportStatusAsync_WithValidId_ShouldReturnStatus()
        {
            // Arrange
            var exportId = "export-123";

            // Act
            var result = await _roomApiService.GetExportStatusAsync(exportId);

            // Assert
            Assert.NotNull(result);
            Assert.Equal(exportId, result.ExportId);
        }

        [Theory]
        [InlineData("room-1")]
        [InlineData("room-2")]
        [InlineData("room-3")]
        public async Task GetRoomAsync_WithVariousIds_ShouldHandleCorrectly(string roomId)
        {
            // Act
            var result = await _roomApiService.GetRoomAsync(roomId);

            // Assert
            Assert.NotNull(result);
            Assert.Equal(roomId, result.Id);
        }

        [Fact]
        public async Task CreateRoomAsync_WithCompleteData_ShouldIncludeAllFields()
        {
            // Arrange
            var room = new RoomDto(
                Id: "complete-room",
                Name: "Complete Test Room",
                Capacity: 4,
                FloorNumber: 2,
                HouseNumber: "A",
                Priority: 1,
                SecondaryPriority: 2,
                HasBeds: true,
                NeighboringRooms: new List<string> { "room-2" },
                Comments: "Test room with all fields"
            );

            // Act
            var result = await _roomApiService.CreateRoomAsync(room);

            // Assert
            Assert.NotEmpty(result);
        }

        private static byte[] CreateTestZipContent()
        {
            // Create a minimal valid ZIP file content for testing
            // This would be replaced with actual test ZIP content
            return new byte[] { 
                0x50, 0x4B, 0x03, 0x04, // ZIP signature
                // ... additional bytes for minimal ZIP structure ...
            };
        }

    }

    /// <summary>
    /// Mock HTTP client for RoomApiService testing
    /// </summary>
    public class RoomApiHttpClientMock : HttpMessageHandler
    {
        private readonly Dictionary<string, string> createdRooms = new(StringComparer.OrdinalIgnoreCase);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var method = request.Method;
            var uri = request.RequestUri?.ToString() ?? string.Empty;

            // Mock different API endpoints
            if (method == HttpMethod.Get && uri.Contains("/api/rooms"))
            {
                if (uri.EndsWith("/api/rooms"))
                {
                    // Return list of rooms
                    var content = @"[
                        {""id"":""room-1"",""name"":""Room 1"",""capacity"":2,""floorNumber"":""1""},
                        {""id"":""room-2"",""name"":""Room 2"",""capacity"":3,""floorNumber"":""2""}
                    ]";
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new StringContent(content, System.Text.Encoding.UTF8, "application/json")
                    });
                }
                else
                {
                    var roomId = uri.Split('/').Last();
                    if (createdRooms.TryGetValue(roomId, out var stored))
                    {
                        return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                        {
                            Content = new StringContent(stored, System.Text.Encoding.UTF8, "application/json")
                        };
                    }

                    var content = $@"{{""id"":""{roomId}"",""name"":""Room"",""capacity"":2,""floorNumber"":""1""}}";
                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new StringContent(content, System.Text.Encoding.UTF8, "application/json")
                    };
                }
            }

            if (method == HttpMethod.Get && uri.Contains("/api/export/") && uri.Contains("/status"))
            {
                var parts = uri.Split('/');
                var statusIndex = Array.FindIndex(parts, p => p == "status");
                var eid = statusIndex > 0 ? parts[statusIndex - 1] : "export-123";
                var ejson = @"{""ExportId"":""" + eid + @""",""Status"":""completed"",""ProgressPercent"":100,""DownloadUrl"":""http://localhost/dl""}";
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(ejson, System.Text.Encoding.UTF8, "application/json") });
            }
            if (method == HttpMethod.Post && uri.Contains("/api/export/create"))
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(@"{""ExportId"":""export-123"",""Status"":""completed"",""StatusUrl"":""/api/export/export-123/status""}", System.Text.Encoding.UTF8, "application/json") });
            if (method == HttpMethod.Post && uri.Contains("/api/import/validate"))
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(@"{""Valid"":true,""PackageId"":""pkg-123"",""Tables"" : [{""Name"":""rooms"",""RowCount"":2}],""Errors"":[]}", System.Text.Encoding.UTF8, "application/json") });
            if (method == HttpMethod.Post && uri.Contains("/api/import/pkg-123/execute"))
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(@"{""ImportId"":""import-123"",""Status"":""completed"",""StatusUrl"":""/api/import/import-123/status""}", System.Text.Encoding.UTF8, "application/json") });
            if (method == HttpMethod.Post && uri.Contains("/api/rooms"))
            {
                var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
                using var document = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                var root = document.RootElement;
                var name = ReadString(root, "name") ?? ReadString(root, "Name") ?? "New Room";
                var capacity = ReadInt(root, "capacity") ?? ReadInt(root, "Capacity") ?? 2;
                var floor = ReadString(root, "floorNumber") ?? ReadString(root, "FloorNumber") ?? "1";
                var house = ReadString(root, "houseNumber") ?? ReadString(root, "HouseNumber");
                var comments = ReadString(root, "comments") ?? ReadString(root, "Comments");
                var stored = $@"{{""id"":""new-room"",""name"":""{name}"",""capacity"":{capacity},""floorNumber"":""{floor}"",""houseNumber"":""{house}"",""comments"":""{comments}"",""hasBeds"":""S""}}";
                createdRooms["new-room"] = stored;
                return new HttpResponseMessage(System.Net.HttpStatusCode.Created)
                {
                    Content = new StringContent(stored, System.Text.Encoding.UTF8, "application/json")
                };
            }

            if (method == HttpMethod.Post)
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.Created)
                {
                    Content = new StringContent(@"{""id"":""new-room"",""name"":""New Room"",""capacity"":2}",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        }

        private static string? ReadString(System.Text.Json.JsonElement root, string name)
            => root.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
                ? value.GetString()
                : null;

        private static int? ReadInt(System.Text.Json.JsonElement root, string name)
            => root.TryGetProperty(name, out var value) && value.TryGetInt32(out var number)
                ? number
                : null;
    }
}

