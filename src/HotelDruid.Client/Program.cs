using System.Net.Http.Json;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using HotelDruid.Client;
using HotelDruid.Client.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var boot = new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) };
IdentityBoot? identity = null;
try
{
    identity = await boot.GetFromJsonAsync<IdentityBoot>("api/system/identity-front");
}
catch (Exception)
{
    identity = null;
}

var windows = string.Equals(identity?.Provider, "windows", StringComparison.OrdinalIgnoreCase);
var enforced = identity?.Configured == true && (windows || !string.IsNullOrWhiteSpace(identity.BrowserIssuer));
builder.Services.AddSingleton(new AccessMode(enforced, windows));
builder.Services.AddAuthorizationCore();

builder.Services.AddLocalization();
builder.Services.AddScoped<IDeskUserService, DeskUserService>();
builder.Services.AddScoped<IBrowserStorage, BrowserStorage>();
builder.Services.AddScoped<IDeskPreferenceStore, DeskPreferenceStore>();
builder.Services.AddScoped<HotelClock>();
if (enforced && windows)
{
    builder.Services.AddScoped<AuthenticationStateProvider, WindowsDeskAuthenticationStateProvider>();
    builder.Services.AddScoped(sp =>
    {
        var http = new HttpClient(new AnonymousGuestDisplayHandler(new HttpClientHandler())) { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) };
        if (sp.GetRequiredService<IDeskUserService>() is DeskUserService desk)
            desk.Attach(http);
        return http;
    });
}
else if (enforced)
{
    builder.Services.AddOidcAuthentication(options =>
    {
        options.ProviderOptions.Authority = identity!.BrowserIssuer!;
        options.ProviderOptions.ClientId = "HotelDruid-desk";
        options.ProviderOptions.ResponseType = "code";
        options.ProviderOptions.DefaultScopes.Add("profile");
        options.ProviderOptions.DefaultScopes.Add("email");
    });
    builder.Services.AddScoped(sp =>
    {
        var handler = sp.GetRequiredService<AuthorizationMessageHandler>();
        handler.InnerHandler = new HttpClientHandler();
        handler.ConfigureHandler(authorizedUrls: [builder.HostEnvironment.BaseAddress]);
        var http = new HttpClient(new AnonymousGuestDisplayHandler(handler)) { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) };
        if (sp.GetRequiredService<IDeskUserService>() is DeskUserService desk)
            desk.Attach(http);
        return http;
    });
}
else
{
    builder.Services.AddScoped<AuthenticationStateProvider, OpenDeskAuthenticationStateProvider>();
    builder.Services.AddScoped(sp =>
    {
        var http = new HttpClient(new AnonymousGuestDisplayHandler(new HttpClientHandler())) { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) };
        if (sp.GetRequiredService<IDeskUserService>() is DeskUserService desk)
            desk.Attach(http);
        return http;
    });
}
builder.Services.AddScoped<IClientCultureService, ClientCultureService>();
builder.Services.AddScoped<IActiveYearService, ActiveYearService>();
// Register Asset API client service
builder.Services.AddScoped<HotelDruid.Client.Services.IAssetApiService, HotelDruid.Client.Services.AssetApiService>();
// Warehouses and Inventory services
builder.Services.AddScoped<HotelDruid.Client.Services.IRoomApiService, HotelDruid.Client.Services.RoomApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IWarehouseApiService, HotelDruid.Client.Services.WarehouseApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.ITariffApiService, HotelDruid.Client.Services.TariffApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.ITariffAssignmentApiService, HotelDruid.Client.Services.TariffAssignmentApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.ITariffSeasonApiService, HotelDruid.Client.Services.TariffSeasonApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.ITariffPlanningApiService, HotelDruid.Client.Services.TariffPlanningApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IInventoryApiService, HotelDruid.Client.Services.InventoryApiService>();
// Layer 1: Configuration entity services
builder.Services.AddScoped<HotelDruid.Client.Services.ICashRegisterApiService, HotelDruid.Client.Services.CashRegisterApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IUserGroupApiService, HotelDruid.Client.Services.UserGroupApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IUserApiService, HotelDruid.Client.Services.UserApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.ISettingApiService, HotelDruid.Client.Services.SettingApiService>();

// Layer 2: Guest and User management services
builder.Services.AddScoped<HotelDruid.Client.Services.IClientApiService, HotelDruid.Client.Services.ClientApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IUserPrivilegeApiService, HotelDruid.Client.Services.UserPrivilegeApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IUserRelationApiService, HotelDruid.Client.Services.UserRelationApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IGroupMembershipApiService, HotelDruid.Client.Services.GroupMembershipApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IExtraCostApiService, HotelDruid.Client.Services.ExtraCostApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IAssignmentRuleApiService, HotelDruid.Client.Services.AssignmentRuleApiService>();

// Layer 4: Transactional entity services
builder.Services.AddScoped<HotelDruid.Client.Services.IBookingApiService, HotelDruid.Client.Services.BookingApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.ICalendarHtmlExportApiService, HotelDruid.Client.Services.CalendarHtmlExportApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IBookingFinanceApiService, HotelDruid.Client.Services.BookingFinanceApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.PrivacyApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.MaintenanceApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.EventsApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.ComplianceApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IBookingCostApiService, HotelDruid.Client.Services.BookingCostApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IBookingGuestApiService, HotelDruid.Client.Services.BookingGuestApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.ICancelledBookingApiService, HotelDruid.Client.Services.CancelledBookingApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IExpenseApiService, HotelDruid.Client.Services.ExpenseApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IMoneyHistoryApiService, HotelDruid.Client.Services.MoneyHistoryApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IPosSaleApiService, HotelDruid.Client.Services.PosSaleApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IMessageApiService, HotelDruid.Client.Services.MessageApiService>();
builder.Services.AddScoped<HotelDruid.Client.Services.IContractTemplateApiService, HotelDruid.Client.Services.ContractTemplateApiService>();

var host = builder.Build();
var cultureService = host.Services.GetRequiredService<IClientCultureService>();
await cultureService.InitializeAsync();
var deskUser = host.Services.GetRequiredService<IDeskUserService>();
await deskUser.InitializeAsync();
var activeYearService = host.Services.GetRequiredService<IActiveYearService>();
await activeYearService.InitializeAsync();

await host.RunAsync();

internal sealed class IdentityBoot
{
    public bool Configured { get; set; }
    public string? BrowserIssuer { get; set; }
    public string? Provider { get; set; }
}

