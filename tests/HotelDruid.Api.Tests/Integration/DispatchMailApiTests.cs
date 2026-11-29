using System.Net;
using System.Net.Http.Json;
using HotelDruid.Api;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class DispatchMailApiTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _testDataRoot = null!;

    public Task InitializeAsync()
    {
        _testDataRoot = Path.Combine(Path.GetTempPath(), $"api-dispatch-mail-{Guid.NewGuid()}");
        Directory.CreateDirectory(_testDataRoot);
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseSetting("DataRoot", _testDataRoot));
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        if (Directory.Exists(_testDataRoot))
        {
            try { Directory.Delete(_testDataRoot, true); } catch { }
        }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task A_ready_mail_can_be_opened_and_then_marked_processed()
    {
        var stored = await _client.PostAsJsonAsync("/api/dispatch", new
        {
            Direction = "out",
            Channel = "email",
            To = "guest@example.com",
            Subject = "Invoice 2026-00042",
            Body = "<p>Rechnung</p>",
            Eml = "Subject: stored-file\r\n\r\nHello from the file",
            InvoiceNumber = "2026-00042",
            Status = "ready"
        });
        Assert.Equal(HttpStatusCode.Created, stored.StatusCode);
        var created = await stored.Content.ReadFromJsonAsync<DispatchMessageDto>();
        Assert.False(string.IsNullOrWhiteSpace(created!.Id));

        var file = await _client.GetAsync($"/api/dispatch/{created.Id}/eml");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("message/rfc822", file.Content.Headers.ContentType?.MediaType);
        Assert.Contains("stored-file", await file.Content.ReadAsStringAsync());
        Assert.Contains("2026-00042.eml", file.Content.Headers.ContentDisposition?.FileName);

        var plain = await _client.PostAsJsonAsync("/api/dispatch", new
        {
            Direction = "out",
            Channel = "email",
            To = "plain@example.com",
            Subject = "Note",
            Body = "<p>Plain letter</p>",
            Status = "ready"
        });
        var plainRow = await plain.Content.ReadFromJsonAsync<DispatchMessageDto>();
        var built = await _client.GetStringAsync($"/api/dispatch/{plainRow!.Id}/eml");
        Assert.Contains("To: plain@example.com", built);
        Assert.Contains("Plain letter", built);

        var marked = await _client.PostAsJsonAsync($"/api/dispatch/{created.Id}/relayed", new { });
        Assert.Equal(HttpStatusCode.OK, marked.StatusCode);
        var list = await _client.GetFromJsonAsync<List<DispatchMessageDto>>("/api/dispatch");
        var row = list!.Single(item => item.Id == created.Id);
        Assert.Equal("relayed", row.Status);
    }
}
