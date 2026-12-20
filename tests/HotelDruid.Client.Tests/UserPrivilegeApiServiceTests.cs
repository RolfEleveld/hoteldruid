using System.Net;
using System.Text;
using HotelDruid.Client.Services;
using Xunit;

namespace HotelDruid.Client.Tests.Unit.Services;

public class UserPrivilegeApiServiceTests
{
    [Fact]
    public async Task ListAsync_WithoutUserFilter_RequestsUnfilteredEndpointAndReturnsRecords()
    {
        var handler = new RecordingPrivilegeHandler();
        var service = new UserPrivilegeApiService(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") });

        var records = await service.ListAsync();

        Assert.Equal("/api/user-privileges", handler.LastPathAndQuery);
        Assert.Equal(2, records.Count);
        Assert.Contains(records, r => r.UserId == 12 && r.Year == 2025);
        Assert.Contains(records, r => r.UserId == 18 && r.Year == 2026);
    }

    [Fact]
    public async Task GetByUserAsync_WithUserId_KeepsUserFilter()
    {
        var handler = new RecordingPrivilegeHandler();
        var service = new UserPrivilegeApiService(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") });

        var records = await service.GetByUserAsync(12);

        Assert.Equal("/api/user-privileges?userId=12", handler.LastPathAndQuery);
        Assert.Single(records);
        Assert.Equal(12, records[0].UserId);
    }

    private sealed class RecordingPrivilegeHandler : HttpMessageHandler
    {
        public string LastPathAndQuery { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastPathAndQuery = request.RequestUri?.PathAndQuery ?? "";
            var query = request.RequestUri?.Query ?? "";
            var json = query.Contains("userId=12", StringComparison.Ordinal)
                ? """[{"id":"priv-1","userId":12,"year":2025,"bookingInsertPriv":"yes"}]"""
                : """[{"id":"priv-1","userId":12,"year":2025,"bookingInsertPriv":"yes"},{"id":"priv-2","userId":18,"year":2026,"bookingInsertPriv":"no"}]""";

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
