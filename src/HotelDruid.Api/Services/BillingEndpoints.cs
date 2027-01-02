using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Api.Services;

public static class BillingEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapPost("/api/billing/payers", async (BillingPayerWriteDto request, BillingService billing) =>
        {
            try { return Results.Created("/api/billing/payers", await billing.CreatePayerAsync(request)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("CreateBillingPayer");

        app.MapGet("/api/billing/payers", async (BillingService billing) =>
            Results.Ok(await billing.ListPayersAsync()))
            .HasRole(DeskRole.Administrator).WithName("ListBillingPayers");

        app.MapGet("/api/billing/payers/{id}", async (string id, BillingService billing) =>
        {
            var payer = await billing.GetPayerAsync(id);
            return payer is null ? Results.NotFound() : Results.Ok(payer);
        }).HasRole(DeskRole.Administrator).WithName("GetBillingPayer");

        app.MapGet("/api/billing/bookings/{year:int}/{id}/parties", async (int year, string id, BillingService billing) =>
        {
            try { return Results.Ok(await billing.GetBookingPartiesAsync(id, year)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("GetBookingParties");

        app.MapPut("/api/billing/bookings/{year:int}/{id}/parties", async (int year, string id, BookingPartiesDto request, BillingService billing) =>
        {
            try { return Results.Ok(await billing.SaveBookingPartiesAsync(id, year, request)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("SaveBookingParties");

        app.MapPut("/api/billing/bookings/{year:int}/{id}/payers", async (int year, string id, BookingBillingLinkDto link, BillingService billing, IKeyValueStore store) =>
        {
            var booking = await store.GetAsync<BookingStorageModel>("bookings", id);
            if (booking is null || booking.Year != year) return Results.NotFound();
            await billing.LinkBookingPayersAsync(id, link);
            return Results.NoContent();
        }).HasRole(DeskRole.Administrator).WithName("LinkBookingPayers");

        app.MapPost("/api/billing/prepayments", async (BillingPrepaymentRequest request, BillingService billing) =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(request.BookingId) && request.Year > 0)
                    await billing.MigrateBookingAsync(request.BookingId, request.Year);
                var created = await billing.CreatePrepaymentDraftAsync(request);
                return Results.Created($"/api/billing/documents/{created.Id}", created);
            }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("CreatePrepaymentDraft");

        app.MapPost("/api/billing/documents/{id}/payments", async (string id, BillingPrepaymentPaymentRequest request, BillingService billing) =>
        {
            try { return Results.Created($"/api/billing/documents/{id}/payments", await billing.RecordPrepaymentPaymentAsync(id, request)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("RecordPrepaymentPayment");

        app.MapPost("/api/billing/documents/final", async (BillingDraftRequest request, BillingService billing) =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(request.BookingId) && request.Year > 0)
                    await billing.MigrateBookingAsync(request.BookingId, request.Year);
                var created = await billing.CreateFinalDraftAsync(request);
                return Results.Created($"/api/billing/documents/{created.Id}", created);
            }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("CreateFinalInvoiceDraft");

        app.MapPost("/api/billing/documents/draft", async (BillingDraftRequest request, BillingService billing) =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(request.BookingId) && request.Year > 0)
                    await billing.MigrateBookingAsync(request.BookingId, request.Year);
                var created = await billing.CreateDraftFromFolioAsync(request);
                return Results.Created($"/api/billing/documents/{created.Id}", created);
            }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("CreateBillingDraft");

        app.MapGet("/api/billing/documents", async (string? bookingId, int? year, BillingService billing) =>
        {
            if (!string.IsNullOrWhiteSpace(bookingId) && year is > 0)
                await billing.MigrateBookingAsync(bookingId, year.Value);
            return Results.Ok(await billing.ListDocumentsAsync(bookingId, year));
        }).HasRole(DeskRole.Administrator).WithName("ListBillingDocuments");

        app.MapGet("/api/billing/documents/{id}", async (string id, BillingService billing) =>
        {
            var document = await billing.GetDocumentAsync(id);
            return document is null ? Results.NotFound() : Results.Ok(document);
        }).HasRole(DeskRole.Administrator).WithName("GetBillingDocument");

        app.MapPut("/api/billing/documents/{id}", async (string id, BillingDocumentDto request, BillingService billing) =>
        {
            try
            {
                await billing.RejectIssuedEditAsync(id);
                var incoming = new BillingDocumentStorage
                {
                    PayerId = request.PayerId,
                    RelatedDocumentId = request.RelatedDocumentId,
                    RelationType = request.RelationType,
                    Currency = request.Currency,
                    ExchangeRate = request.ExchangeRate,
                    Lines = request.Lines?.Select(line => new BillingLineStorage
                    {
                        Description = line.Description,
                        Quantity = line.Quantity,
                        UnitAmount = line.UnitAmount,
                        Net = line.Net,
                        Tax = line.Tax,
                        Gross = line.Gross,
                        TaxCategory = line.TaxCategory,
                        TaxRate = line.TaxRate,
                        ExemptionReason = line.ExemptionReason,
                        CityTax = line.CityTax,
                        BaseNet = line.BaseNet,
                        BaseTax = line.BaseTax,
                        BaseGross = line.BaseGross
                    }).ToList() ?? []
                };
                return Results.Ok(await billing.UpdateDraftAsync(id, incoming));
            }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("UpdateBillingDraft");

        app.MapPost("/api/billing/documents/{id}/issue", async (string id, BillingIssueRequest? request, BillingService billing) =>
        {
            try
            {
                await billing.EnsureMigratedAsync();
                return Results.Ok(await billing.IssueAsync(id, request));
            }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("IssueBillingDocument");

        app.MapPost("/api/billing/documents/{id}/credit", async (string id, BillingCreditRequest request, BillingService billing) =>
        {
            try { return Results.Created("/api/billing/documents", await billing.CreateCreditNoteAsync(id, request)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("CreateCreditNote");

        app.MapGet("/api/billing/groups/{groupKey}", async (string groupKey, BillingService billing) =>
        {
            try { return Results.Ok(await billing.GetGroupFolioAsync(Uri.UnescapeDataString(groupKey))); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("GetGroupFolio");

        app.MapPut("/api/billing/groups/{groupKey}", async (string groupKey, GroupFolioWriteDto request, BillingService billing) =>
        {
            try { return Results.Ok(await billing.SaveGroupFolioAsync(Uri.UnescapeDataString(groupKey), request)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("SaveGroupFolio");

        app.MapPost("/api/billing/groups/invoice", async (GroupInvoiceRequest request, BillingService billing) =>
        {
            try
            {
                var draft = await billing.CreateGroupDraftAsync(request);
                return Results.Created($"/api/billing/documents/{draft.Id}", draft);
            }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("CreateGroupInvoiceDraft");

        app.MapGet("/api/billing/groups/{groupKey}/commission", async (string groupKey, ChannelCommissionService commissions) =>
        {
            var row = await commissions.GetAsync(Uri.UnescapeDataString(groupKey));
            return row is null ? Results.NotFound() : Results.Ok(row);
        }).HasRole(DeskRole.Administrator).WithName("GetGroupCommission");

        app.MapGet("/api/billing/bookings/{year:int}/{id}/folios", async (int year, string id, BillingService billing) =>
        {
            try { return Results.Ok(await billing.ListBookingFoliosAsync(id, year)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("ListBookingFolios");

        app.MapGet("/api/billing/groups/{groupKey}/folios", async (string groupKey, BillingService billing) =>
        {
            try { return Results.Ok(await billing.ListGroupFoliosAsync(Uri.UnescapeDataString(groupKey))); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("ListGroupFolios");

        app.MapPost("/api/billing/folios", async (BillingFolioWriteDto request, BillingService billing) =>
        {
            try { return Results.Created("/api/billing/folios", await billing.CreateFolioAsync(request)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("CreateBillingFolio");

        app.MapPost("/api/billing/folios/{id}/move", async (string id, BillingChargeMoveRequest request, BillingService billing) =>
        {
            try { return Results.Ok(await billing.MoveOrSplitChargeAsync(id, request)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("MoveFolioCharge");

        app.MapGet("/api/billing/debtors", async (BillingService billing) =>
            Results.Ok(await billing.ListDebtorsAsync()))
            .HasRole(DeskRole.Administrator).WithName("ListDebtors");

        app.MapGet("/api/billing/debtors/{id}", async (string id, BillingService billing) =>
        {
            var debtor = await billing.GetDebtorAsync(id);
            return debtor is null ? Results.NotFound() : Results.Ok(debtor);
        }).HasRole(DeskRole.Administrator).WithName("GetDebtor");

        app.MapPut("/api/billing/debtors/{id}", async (string id, BillingDebtorWriteDto request, BillingService billing) =>
        {
            try { return Results.Ok(await billing.UpdateDebtorAsync(id, request)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("UpdateDebtor");

        app.MapGet("/api/billing/debtors/{id}/open-items", async (string id, BillingService billing) =>
        {
            try { return Results.Ok(await billing.ListOpenItemsAsync(id)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("ListDebtorOpenItems");

        app.MapGet("/api/billing/debtors/{id}/aging", async (string id, BillingService billing) =>
            Results.Ok(await billing.AgingAsync(id)))
            .HasRole(DeskRole.Administrator).WithName("GetDebtorAging");

        app.MapGet("/api/billing/dunning/preview", async (string? propertyId, BillingService billing) =>
        {
            try { return Results.Ok(await billing.PreviewDunningAsync(propertyId)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("PreviewDunning");

        app.MapPost("/api/billing/dunning/run", async (string? propertyId, BillingService billing) =>
        {
            try { return Results.Ok(await billing.RunDunningAsync(propertyId)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("RunDunning");

        app.MapGet("/api/billing/dunning/runs", async (BillingService billing) =>
            Results.Ok(await billing.ListDunningRunsAsync()))
            .HasRole(DeskRole.Administrator).WithName("ListDunningRuns");

        app.MapGet("/api/billing/dunning/documents", async (string? debtorId, string? invoiceId, BillingService billing) =>
            Results.Ok(await billing.ListDunningDocumentsAsync(debtorId, invoiceId)))
            .HasRole(DeskRole.Administrator).WithName("ListDunningDocuments");

        app.MapGet("/api/billing/dunning/documents/{id}/render", async (
            string id,
            string? language,
            BillingService billing,
            IDocumentRenderService renderer,
            IKeyValueStore store) =>
        {
            var doc = await billing.GetDunningDocumentAsync(id);
            if (doc is null) return Results.NotFound();
            var lang = BillingService.NormalizeLanguage(language ?? doc.Language);
            var templateType = BillingService.DunningTemplateFor(lang);
            var templateIdx = await store.GetIndexAsync("contract_templates");
            if (!templateIdx.TryGetValue(templateType + "_1", out var templateGuid)) return Results.NotFound();
            var template = await store.GetAsync<ContractTemplateStorageModel>("contract_templates", templateGuid);
            if (template is null) return Results.NotFound();
            var context = BillingRender.Dunning(doc, templateType);
            var html = renderer.RenderHtml(template.Content ?? string.Empty, context);
            return Results.Content(html, "text/html; charset=utf-8");
        }).HasRole(DeskRole.Administrator).WithName("RenderDunningDocument");

        app.MapPut("/api/billing/debtors/{id}/dunning-pause", async (string id, BillingDunningPauseRequest request, BillingService billing) =>
        {
            try { return Results.Ok(await billing.PauseDebtorDunningAsync(id, request)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("PauseDebtorDunning");

        app.MapPut("/api/billing/open-items/{invoiceId}/dunning-pause", async (string invoiceId, BillingDunningPauseRequest request, BillingService billing) =>
        {
            try { return Results.Ok(await billing.PauseOpenItemDunningAsync(invoiceId, request)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("PauseOpenItemDunning");

        app.MapPost("/api/billing/open-items/{invoiceId}/dunning/advance", async (string invoiceId, BillingService billing) =>
        {
            try { return Results.Ok(await billing.AdvanceOpenItemDunningAsync(invoiceId)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("AdvanceOpenItemDunning");

        app.MapPost("/api/billing/dunning/documents/{id}/sent", async (string id, BillingDunningSentRequest? request, BillingService billing) =>
        {
            try { return Results.Ok(await billing.RecordDunningDocumentSentAsync(id, request ?? new BillingDunningSentRequest())); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("RecordDunningDocumentSent");

        app.MapGet("/api/billing/documents/{id}/einvoice/{format}", async (
            string id,
            string format,
            string? progressiveId,
            BillingService billing,
            ISystemConfigurationStore configStore,
            IEnumerable<IEInvoiceFormat> formats) =>
        {
            var fmt = formats.FirstOrDefault(f => string.Equals(f.FormatId, format, StringComparison.OrdinalIgnoreCase));
            var config = await configStore.GetAsync() ?? new HotelDruid.Shared.Configuration.SystemConfiguration();
            if (fmt is null || !fmt.IsActive(config))
                return Results.NotFound();

            var doc = await billing.GetDocumentAsync(id);
            if (doc is null) return Results.NotFound();
            if (!BillingDocumentState.IsIssuedFamily(doc.State))
                return Results.Conflict(new { error = "Only issued documents can be exported as e-invoices." });

            try
            {
                var generated = fmt.Generate(doc, config, progressiveId);
                return Results.File(System.Text.Encoding.UTF8.GetBytes(generated.Xml), generated.ContentType, generated.FileName);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).HasRole(DeskRole.Administrator).WithName("DownloadBillingEInvoice");

        app.MapGet("/api/billing/documents/{id}/fatturapa", async (
            string id,
            string? progressiveId,
            BillingService billing,
            ISystemConfigurationStore configStore,
            IEnumerable<IEInvoiceFormat> formats,
            IEventPublisher events) =>
        {
            var fmt = formats.FirstOrDefault(f => string.Equals(f.FormatId, "fatturapa", StringComparison.OrdinalIgnoreCase));
            var config = await configStore.GetAsync() ?? new HotelDruid.Shared.Configuration.SystemConfiguration();
            if (fmt is null || !fmt.IsActive(config))
                return Results.NotFound();

            var doc = await billing.GetDocumentAsync(id);
            if (doc is null) return Results.NotFound();
            if (!BillingDocumentState.IsIssuedFamily(doc.State))
                return Results.Conflict(new { error = "Only issued documents can be exported as FatturaPA." });

            try
            {
                var generated = fmt.Generate(doc, config, progressiveId);
                await events.PublishAsync(
                    FatturaPaEventTypeContributor.XmlGenerated,
                    "hoteldruid.addon.fatturapa",
                    entityType: "billing_document",
                    entityId: id,
                    payload: new Dictionary<string, object?>
                    {
                        ["documentId"] = id,
                        ["documentNumber"] = doc.Number,
                        ["fileName"] = generated.FileName
                    });
                return Results.File(System.Text.Encoding.UTF8.GetBytes(generated.Xml), generated.ContentType, generated.FileName);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).HasRole(DeskRole.Administrator).WithName("DownloadBillingFatturaPa");

        app.MapPost("/api/billing/documents/{id}/einvoice/{format}/transmit", async (
            string id,
            string format,
            string? progressiveId,
            BillingService billing,
            ISystemConfigurationStore configStore,
            IEnumerable<IEInvoiceFormat> formats,
            IEnumerable<IEInvoiceTransmissionService> transmitters,
            IEventPublisher events,
            CancellationToken ct) =>
        {
            var fmt = formats.FirstOrDefault(f => string.Equals(f.FormatId, format, StringComparison.OrdinalIgnoreCase));
            var tx = transmitters.FirstOrDefault(t => string.Equals(t.FormatId, format, StringComparison.OrdinalIgnoreCase));
            var config = await configStore.GetAsync() ?? new HotelDruid.Shared.Configuration.SystemConfiguration();
            if (fmt is null || tx is null || !fmt.IsActive(config))
                return Results.NotFound();

            var doc = await billing.GetDocumentAsync(id);
            if (doc is null) return Results.NotFound();
            if (!BillingDocumentState.IsIssuedFamily(doc.State))
                return Results.Conflict(new { error = "Only issued documents can be transmitted." });

            try
            {
                var generated = fmt.Generate(doc, config, progressiveId);
                var txResult = await tx.TransmitAsync(generated, config, ct);
                if (string.Equals(format, "fatturapa", StringComparison.OrdinalIgnoreCase))
                {
                    await events.PublishAsync(
                        FatturaPaEventTypeContributor.SdiDryRunPrepared,
                        "hoteldruid.addon.fatturapa",
                        entityType: "billing_document",
                        entityId: id,
                        payload: new Dictionary<string, object?>
                        {
                            ["documentId"] = id,
                            ["documentNumber"] = doc.Number,
                            ["fileName"] = generated.FileName,
                            ["dryRun"] = txResult.DryRun,
                            ["transmitted"] = txResult.Transmitted
                        },
                        cancellationToken: ct);
                }
                return Results.Ok(txResult);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).HasRole(DeskRole.Administrator).WithName("TransmitBillingEInvoice");

        app.MapGet("/api/billing/aging", async (BillingService billing) =>
            Results.Ok(await billing.AgingAsync()))
            .HasRole(DeskRole.Administrator).WithName("GetBillingAging");

        app.MapPost("/api/billing/debtors/{id}/payments", async (string id, BillingDebtorPaymentRequest request, BillingService billing) =>
        {
            try { return Results.Created("/api/billing/debtors/" + id + "/payments", await billing.RecordDebtorPaymentAsync(id, request)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("RecordDebtorPayment");

        app.MapPost("/api/billing/debtors/payments/{paymentId}/allocate", async (string paymentId, BillingAllocateRequest request, BillingService billing) =>
        {
            try { return Results.Ok(await billing.AllocateDebtorPaymentAsync(paymentId, request)); }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("AllocateDebtorPayment");

        app.MapGet("/api/billing/debtors/{id}/statement", async (
            string id,
            string? language,
            BillingService billing,
            IDocumentRenderService renderer,
            IKeyValueStore store) =>
        {
            try
            {
                var debtor = await billing.GetDebtorAsync(id);
                if (debtor is null) return Results.NotFound();
                var items = await billing.ListOpenItemsAsync(id);
                var lang = BillingService.NormalizeLanguage(language ?? debtor.Language);
                var templateType = BillingService.StatementTemplateFor(lang);
                var templateIdx = await store.GetIndexAsync("contract_templates");
                if (!templateIdx.TryGetValue(templateType + "_1", out var templateGuid)) return Results.NotFound();
                var template = await store.GetAsync<ContractTemplateStorageModel>("contract_templates", templateGuid);
                if (template is null) return Results.NotFound();
                var context = BillingRender.Statement(debtor, items, templateType, billing.AsOfDate());
                var html = renderer.RenderHtml(template.Content ?? string.Empty, context);
                return Results.File(System.Text.Encoding.UTF8.GetBytes(html), "text/html; charset=utf-8");
            }
            catch (BillingException ex) { return Error(ex); }
        }).HasRole(DeskRole.Administrator).WithName("RenderDebtorStatement");

        app.MapGet("/api/billing/documents/{id}/render", async (
            string id,
            string? format,
            BillingService billing,
            IDocumentRenderService renderer,
            IKeyValueStore store,
            ISystemConfigurationStore configurationStore,
            CountryComplianceLoader complianceLoader) =>
        {
            var document = await billing.GetDocumentAsync(id);
            if (document is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(document.BookingId) || document.Year <= 0)
                return Results.BadRequest(new { error = "The document is not tied to a booking." });

            var templateType = BillingService.TemplateFor(document.Payer?.Language, document.Type);
            var context = await renderer.BuildContextAsync(document.BookingId, document.Year, templateType);
            if (context is null) return Results.NotFound();
            var booking = await store.GetAsync<BookingStorageModel>("bookings", document.BookingId);
            string? bookerName = null;
            var bookerId = booking?.BookerId;
            if (string.IsNullOrWhiteSpace(bookerId) && booking is not null)
                bookerId = BookingParties.Find(BookingParties.Resolve(booking), BookingPartyRole.Booker)?.ClientId;
            if (!string.IsNullOrWhiteSpace(bookerId))
            {
                var booker = await store.GetAsync<ClientStorageModel>("clients", bookerId);
                if (booker is not null)
                    bookerName = string.Join(" ", new[] { booker.FirstName, booker.LastName }.Where(part => !string.IsNullOrWhiteSpace(part)));
            }
            string? relatedNumber = null;
            if (!string.IsNullOrWhiteSpace(document.RelatedDocumentId))
                relatedNumber = (await billing.GetDocumentAsync(document.RelatedDocumentId))?.Number ?? document.RelatedDocumentId;
            context = BillingRender.Overlay(context, document, bookerName, relatedNumber);

            if (string.Equals(format, "einvoice", StringComparison.OrdinalIgnoreCase)
                || string.Equals(format, "zugferd", StringComparison.OrdinalIgnoreCase))
            {
                if (!BillingDocumentState.IsIssuedFamily(document.State))
                    return Results.Conflict(new { error = "EN 16931 export reads the issued snapshot." });
                var snapshot = await billing.GetIssuedSnapshotAsync(id);
                if (snapshot is null)
                    return Results.NotFound();
                var sysCfg = await configurationStore.GetAsync();
                En16931Options? enOptions = null;
                var deEInv = sysCfg?.Compliance?.Germany?.EInvoice;
                var dePackActive = HotelDruid.Shared.Compliance.GermanyComplianceRegistration.IsPackEnabled(sysCfg) && deEInv?.Enabled == true;
                var zugferdRequested = string.Equals(format, "zugferd", StringComparison.OrdinalIgnoreCase);
                if (zugferdRequested && !GermanyComplianceRegistration.IsPackEnabled(sysCfg))
                    return Results.BadRequest(new { error = "ZUGFeRD PDF/A-3b is provided by the German compliance pack, which is not enabled for this hotel." });
                var dePackEnabled = GermanyComplianceRegistration.IsPackEnabled(sysCfg);
                var wantZugferd = dePackEnabled
                    && (zugferdRequested || (dePackActive && string.Equals(deEInv?.Profile, "zugferd-en16931", StringComparison.OrdinalIgnoreCase)));
                if (dePackActive)
                {
                    enOptions = new En16931Options(
                        XRechnungProfile: string.Equals(deEInv!.Profile, "xrechnung-cii", StringComparison.OrdinalIgnoreCase),
                        BuyerReference: deEInv.DefaultLeitwegId ?? snapshot.Number,
                        SellerContactName: deEInv.SellerContactName ?? snapshot.Seller?.Name,
                        SellerContactPhone: deEInv.SellerContactPhone,
                        SellerContactEmail: deEInv.SellerContactEmail ?? snapshot.Seller?.Email,
                        SellerElectronicAddress: deEInv.SellerContactEmail ?? snapshot.Seller?.Email,
                        BuyerElectronicAddress: snapshot.Payer?.Email,
                        SellerTaxNumber: deEInv.TaxNumber,
                        SellerIban: deEInv.SellerIban,
                        PaymentTermsDescription: deEInv.PaymentTerms);
                }
                var safeNum = string.IsNullOrWhiteSpace(snapshot.Number) ? id : snapshot.Number;
                if (wantZugferd)
                {
                    var zugferd = complianceLoader.GetDocumentRenderer(GermanyComplianceRegistration.CountryCode, "zugferd", sysCfg);
                    if (zugferd is null)
                        return Results.BadRequest(new { error = "The German compliance pack is enabled but its ZUGFeRD renderer is not available." });
                    var pdfBytes = zugferd.Render(new ComplianceDocumentRenderRequest(
                        ToComplianceInvoiceView(snapshot),
                        En16931Invoice.Write(snapshot, enOptions),
                        enOptions is null ? null : new ComplianceInvoiceRenderOptions(
                            XRechnungProfile: enOptions.XRechnungProfile,
                            BuyerReference: enOptions.BuyerReference,
                            SellerTaxNumber: enOptions.SellerTaxNumber,
                            SellerIban: enOptions.SellerIban,
                            PaymentTermsDescription: enOptions.PaymentTermsDescription,
                            DueDate: enOptions.DueDate)));
                    return Results.File(pdfBytes, zugferd.ContentType, $"invoice-{safeNum}{zugferd.FileNameSuffix}");
                }
                var xml = En16931Invoice.Write(snapshot, enOptions);
                return Results.File(System.Text.Encoding.UTF8.GetBytes(xml), "application/xml", $"invoice-{safeNum}.xml");
            }

            var sanitized = templateType;
            var key = $"{sanitized}_1";
            var templateIdx = await store.GetIndexAsync("contract_templates");
            if (!templateIdx.TryGetValue(key, out var templateGuid)) return Results.NotFound();
            var template = await store.GetAsync<ContractTemplateStorageModel>("contract_templates", templateGuid);
            if (template is null) return Results.NotFound();

            var html = renderer.RenderHtml(template.Content ?? string.Empty, context);
            var docFormat = (format?.ToLowerInvariant()) switch
            {
                "print" => DocumentFormat.Print,
                "doc" => DocumentFormat.Doc,
                "eml" => DocumentFormat.Eml,
                _ => DocumentFormat.Html
            };
            var (content, contentType, filename) = renderer.ApplyFormat(html, context, docFormat);
            var bytes = System.Text.Encoding.UTF8.GetBytes(content);
            if (docFormat is DocumentFormat.Print or DocumentFormat.Html)
                return Results.File(bytes, contentType);
            return Results.File(bytes, contentType, filename);
        }).HasRole(DeskRole.Administrator).WithName("RenderBillingDocument");
    }

    /// <summary>Maps the issued snapshot to the pack-neutral invoice view used by country pack document renderers.</summary>
    internal static ComplianceInvoiceView ToComplianceInvoiceView(BillingIssuedSnapshotStorage snapshot)
    {
        static ComplianceInvoicePartyView? Party(BillingPartySnapshotStorage? p) => p is null ? null : new ComplianceInvoicePartyView(
            p.Name, p.Street, p.StreetNumber, p.PostalCode, p.City, p.Country, p.VatNumber);
        return new ComplianceInvoiceView(
            DocumentId: snapshot.DocumentId,
            Number: snapshot.Number,
            Type: snapshot.Type,
            Currency: snapshot.Currency,
            IssuedUtc: snapshot.IssuedUtc,
            Seller: Party(snapshot.Seller),
            Payer: Party(snapshot.Payer),
            Lines: snapshot.Lines.Select(l => new ComplianceInvoiceLine(l.Description, l.Net, l.Tax, l.Gross, l.TaxRate)).ToList(),
            NetTotal: snapshot.NetTotal,
            TaxTotal: snapshot.TaxTotal,
            CityTaxTotal: snapshot.CityTaxTotal,
            GrossTotal: snapshot.GrossTotal,
            PrepaidAmount: snapshot.PrepaidAmount);
    }

    private static IResult Error(BillingException ex)
        => ex.StatusCode == 404 ? Results.NotFound(new { error = ex.Message })
            : ex.StatusCode == 409 ? Results.Conflict(new { error = ex.Message })
            : Results.BadRequest(new { error = ex.Message });
}
