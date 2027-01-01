using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.Json;
using System.Xml.Linq;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HotelDruid.Api.Tests.Integration;

public sealed partial class ItalyComplianceApiTests
{
    [Fact]
    public async Task Generated_compliance_documents_are_exported_retained_erased_and_purged()
    {
        Start(new DateTime(2027, 3, 17, 14, 0, 0, DateTimeKind.Utc));
        var put = await _client.PutAsJsonAsync("/api/system/configuration", BuildItalyConfig());
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());

        async Task<string> CreateGuestAsync(string surname, string document)
        {
            var response = await _client.PostAsJsonAsync("/api/clients", new
            {
                lastName = surname,
                firstName = "Anna",
                gender = "F",
                dateOfBirth = "1985-05-05",
                birthCity = "Parma",
                birthRegion = "PR",
                birthNation = "IT",
                nationality = "IT",
                nation = "IT",
                region = "PR",
                city = "Parma",
                documentType = "ID",
                documentNumber = document,
                complianceFields = new Dictionary<string, string>
                {
                    ["it.alloggiati.guestRole"] = "16",
                    ["it.alloggiati.birthNationCode"] = "100000100",
                    ["it.alloggiati.birthPlaceCode"] = "408034027",
                    ["it.alloggiati.citizenshipCode"] = "100000100",
                    ["it.alloggiati.documentTypeCode"] = "IDENT",
                    ["it.alloggiati.documentIssuePlaceCode"] = "408034027",
                    ["it.cityTax.exemptionCode"] = "TESTEXEMPTION",
                    ["it.istat.residenceMunicipalityCode"] = "408034027",
                    ["it.istat.tourismType"] = "Culturale",
                    ["it.istat.transport"] = "Auto"
                }
            });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            var id = (await response.Content.ReadFromJsonAsync<IdOnly>(Json))!.Id;

            var room = await _client.PostAsJsonAsync("/api/rooms", new { name = surname, capacity = 2, hasBeds = "S" });
            room.EnsureSuccessStatusCode();
            var roomId = (await room.Content.ReadFromJsonAsync<IdOnly>(Json))!.Id;
            var booking = await _client.PostAsJsonAsync("/api/bookings", new
            {
                year = 2027,
                clientId = id,
                roomId,
                arrivalDate = "2027-03-15",
                departureDate = "2027-03-17",
                status = "confirmed",
                expectedGuestCount = 1
            });
            Assert.True(booking.IsSuccessStatusCode, await booking.Content.ReadAsStringAsync());
            return id;
        }

        async Task<ComplianceDocumentRecord> GenerateAsync(string obligation)
        {
            var response = await _client.PostAsJsonAsync($"/api/compliance/IT/obligations/{obligation}/generate",
                new CompliancePeriodRequest(new DateOnly(2027, 3, 15), new DateOnly(2027, 3, 17)));
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<ComplianceDocumentRecord>(Json))!;
        }

        async Task<string> DownloadAsync(ComplianceDocumentRecord doc)
            => await _client.GetStringAsync($"/api/compliance/IT/documents/{doc.DocumentId}");

        static string RelativePayload(ComplianceDocumentRecord doc)
            => Path.Combine("compliance", "IT", doc.ObligationId, doc.DocumentId + ".payload");

        var first = await CreateGuestAsync("Bianchi", "DOC11111");
        var second = await CreateGuestAsync("Ferretti", "DOC22222");

        var police = await GenerateAsync("alloggiati-web");
        var policeAgain = await GenerateAsync("alloggiati-web");
        Assert.NotEqual(police.DocumentId, policeAgain.DocumentId);
        Assert.Contains("DOC11111", await DownloadAsync(police));

        var istat = await GenerateAsync("istat-statistics");
        var tax = await GenerateAsync("city-tax-periodic");
        var annual = await GenerateAsync("city-tax-annual");

        var policeOriginal = await DownloadAsync(police);
        var istatOriginal = await DownloadAsync(istat);
        var allCheckInIds = XDocument.Parse(istatOriginal).Descendants("idswh").Select(e => e.Value).Distinct().ToList();
        Assert.Equal(2, allCheckInIds.Count);
        var firstCheckInIds = new List<string>();

        // GDPR JSON and CSV exports contain only the requesting guest's document records.
        var json = await _client.GetStringAsync($"/api/privacy/subjects/client:{first}/export?format=json");
        using (var parsed = JsonDocument.Parse(json))
        {
            var docs = parsed.RootElement.GetProperty("complianceDocuments").EnumerateArray().ToList();
            Assert.Equal(4, docs.Count);
            var exported = string.Join("\n", docs.Select(d => d.GetRawText()));
            Assert.Contains("BIANCHI", exported);
            Assert.DoesNotContain("FERRETTI", exported);
            firstCheckInIds = docs
                .Where(d => d.GetProperty("format").GetString() == "ross1000-xml")
                .SelectMany(d => d.GetProperty("records").EnumerateArray())
                .Select(r => XElement.Parse(r.GetString()!).Element("idswh")!.Value)
                .Distinct()
                .ToList();
            Assert.Single(firstCheckInIds);
        }

        var zipBytes = await _client.GetByteArrayAsync($"/api/privacy/subjects/client:{first}/export?format=csv");
        using (var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read))
        {
            async Task<string> ReadEntry(string name)
            {
                var entry = zip.GetEntry(name);
                Assert.NotNull(entry);
                using var reader = new StreamReader(entry!.Open());
                return await reader.ReadToEndAsync();
            }
            var fields = await ReadEntry("compliance_fields.csv");
            Assert.Contains("it.cityTax.exemptionCode", fields);
            Assert.Contains("TESTEXEMPTION", fields);
            var docs = await ReadEntry("compliance_documents.csv");
            Assert.Contains("DOC11111", docs);
            Assert.DoesNotContain("DOC22222", docs);
        }

        async Task EraseAsync(string id)
        {
            var response = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{id}/erase", new { confirm = true });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }

        // Active legal holds retain police and city-tax documents; statistical entries are removed.
        await EraseAsync(first);
        Assert.Equal(policeOriginal, await DownloadAsync(police));
        // Disabling the pack must not prevent later privacy or retention operations.
        var istatAfter = await DownloadAsync(istat);
        var remainingCheckInIds = XDocument.Parse(istatAfter).Descendants("idswh").Select(e => e.Value).Distinct().ToList();
        Assert.DoesNotContain(firstCheckInIds[0], remainingCheckInIds);
        Assert.Equal(allCheckInIds.Single(id => id != firstCheckInIds[0]), Assert.Single(remainingCheckInIds));
        XDocument.Parse(istatAfter);
        Assert.NotEqual(istatOriginal, istatAfter);

        var disabled = await _client.PutAsJsonAsync("/api/system/configuration",
            new SystemConfiguration { DefaultCurrency = "EUR", DefaultYear = 2027 });
        Assert.True(disabled.IsSuccessStatusCode, await disabled.Content.ReadAsStringAsync());

        var privacyStore = _factory.Services.GetRequiredService<ComplianceDocumentStore>();
        var maintenance = _factory.Services.GetRequiredService<DataMaintenanceService>();

        // After five years police records may be erased, while the city-tax record remains until year end + 5.
        _clock.UtcNow = new DateTime(2032, 3, 18, 12, 0, 0, DateTimeKind.Utc);
        await EraseAsync(second);
        foreach (var doc in new[] { police, policeAgain })
        {
            var remaining = await DownloadAsync(doc);
            Assert.Contains("BIANCHI", remaining);
            Assert.DoesNotContain("FERRETTI", remaining);
        }
        var taxAfter = await DownloadAsync(tax);
        Assert.Equal(3, taxAfter.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);

        // Maintenance keeps documents that are still within retention.
        _clock.UtcNow = new DateTime(2032, 12, 31, 12, 0, 0, DateTimeKind.Utc);
        await maintenance.RunAsync(new MaintenanceRunRequest(DryRun: false, IncludeIndexAndCacheValidation: false));
        Assert.False(File.Exists(FindPayload(police)));
        Assert.False(File.Exists(FindPayload(policeAgain)));
        Assert.True(File.Exists(FindPayload(tax)));
        Assert.True(File.Exists(FindPayload(annual)));

        _clock.UtcNow = new DateTime(2033, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        await maintenance.RunAsync(new MaintenanceRunRequest(DryRun: true));
        Assert.True(File.Exists(FindPayload(tax)));

        await maintenance.RunAsync(new MaintenanceRunRequest(DryRun: false, IncludeIndexAndCacheValidation: false));
        Assert.False(File.Exists(FindPayload(tax)));
        Assert.False(File.Exists(FindPayload(annual)));
        Assert.Empty(privacyStore.ExportForClient(second));

        string FindPayload(ComplianceDocumentRecord doc) => Path.Combine(_root, RelativePayload(doc));
    }
}
