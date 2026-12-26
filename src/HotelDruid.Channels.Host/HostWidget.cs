using System.Net;
using System.Text;
using System.Text.Json;
using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

public sealed class HostWidgetPrefill
{
    public string Arrival { get; set; } = "";
    public string Departure { get; set; } = "";
    public string Guests { get; set; } = "1";
    public string RoomType { get; set; } = "";
    public string Offer { get; set; } = "";
    public string Lang { get; set; } = "en";
    public string Token { get; set; } = "";
    public bool Embed { get; set; }
}

/// <summary>
/// Self-contained booking widget. Query values are HTML-escaped before they
/// reach the page. Labels cover English, German, Spanish, and Italian.
/// </summary>
public static class HostWidget
{
    public static readonly string[] Languages = ["en", "de", "es", "it"];

    public static HostWidgetPrefill Read(HttpRequest request)
    {
        var query = request.Query;
        var lang = NormalizeLang(First(query, "lang"));
        var guests = First(query, "guests", "adults");
        if (!int.TryParse(guests, out var count) || count < 1)
            guests = "1";
        else
            guests = count.ToString();

        return new HostWidgetPrefill
        {
            Arrival = First(query, "arrival", "checkin"),
            Departure = First(query, "departure", "checkout"),
            Guests = guests,
            RoomType = First(query, "roomType", "roomtype"),
            Offer = First(query, "offer", "rate", "offerId", "tariffId"),
            Lang = lang,
            Token = First(query, "token", "access_token"),
            Embed = string.Equals(First(query, "embed"), "1", StringComparison.OrdinalIgnoreCase)
        };
    }

    public static string NormalizeLang(string? lang)
    {
        var value = (lang ?? "").Trim().ToLowerInvariant();
        if (value.Length > 2)
            value = value[..2];
        return Languages.Contains(value) ? value : "en";
    }

    public static string Page(HostWidgetPrefill prefill)
    {
        var labels = Labels(prefill.Lang);
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html lang=\"").Append(Esc(prefill.Lang)).Append("\"><head>");
        html.Append("<meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        html.Append("<title>").Append(Esc(labels["title"])).Append("</title>");
        html.Append("<style>").Append(Css()).Append("</style></head><body");
        if (prefill.Embed)
            html.Append(" class=\"embed\"");
        html.Append("><main class=\"wrap\">");
        html.Append("<h1>").Append(Esc(labels["title"])).Append("</h1>");
        html.Append("<p class=\"lead\">").Append(Esc(labels["lead"])).Append("</p>");
        html.Append("<form id=\"stay\" class=\"card\">");
        Field(html, "arrival", "date", labels["arrival"], prefill.Arrival);
        Field(html, "departure", "date", labels["departure"], prefill.Departure);
        Field(html, "guests", "number", labels["guests"], prefill.Guests);
        html.Append("<label>").Append(Esc(labels["language"]));
        html.Append("<select id=\"lang\" name=\"lang\">");
        foreach (var lang in Languages)
        {
            html.Append("<option value=\"").Append(lang).Append('"');
            if (lang == prefill.Lang)
                html.Append(" selected");
            html.Append('>').Append(lang.ToUpperInvariant()).Append("</option>");
        }
        html.Append("</select></label>");
        html.Append("<button type=\"submit\">").Append(Esc(labels["search"])).Append("</button>");
        html.Append("</form>");
        html.Append("<p id=\"status\" class=\"status\" hidden></p>");
        html.Append("<section id=\"quotes\" class=\"quotes\" hidden></section>");
        html.Append("<form id=\"guest\" class=\"card\" hidden>");
        html.Append("<h2>").Append(Esc(labels["guest"])).Append("</h2>");
        Field(html, "firstName", "text", labels["firstName"], "");
        Field(html, "lastName", "text", labels["lastName"], "");
        Field(html, "email", "email", labels["email"], "");
        Field(html, "phone", "tel", labels["phone"], "");
        html.Append("<label>").Append(Esc(labels["notes"]));
        html.Append("<textarea id=\"notes\" name=\"notes\" rows=\"3\"></textarea></label>");
        html.Append("<button type=\"submit\">").Append(Esc(labels["book"])).Append("</button>");
        html.Append("</form>");
        html.Append("<section id=\"done\" class=\"card\" hidden></section>");
        html.Append("</main>");
        html.Append("<script>window.HD_WIDGET=").Append(JsonSerializer.Serialize(new
        {
            lang = prefill.Lang,
            token = prefill.Token,
            roomType = prefill.RoomType,
            offer = prefill.Offer,
            labels
        }, ChannelHostJson.Options)).Append(";</script>");
        html.Append("<script>").Append(PageScript()).Append("</script>");
        html.Append("</body></html>");
        return html.ToString();
    }

    public static string EmbedScript() => """
(function () {
  var script = document.currentScript;
  if (!script) return;
  var host = (script.getAttribute("data-host") || "").replace(/\/$/, "");
  if (!host) return;
  var token = script.getAttribute("data-token") || "";
  var lang = script.getAttribute("data-lang") || "en";
  var target = script.getAttribute("data-target");
  var mount = target ? document.querySelector(target) : script.parentNode;
  if (!mount) return;
  var params = new URLSearchParams();
  params.set("embed", "1");
  if (token) params.set("token", token);
  if (lang) params.set("lang", lang);
  ["checkin", "arrival", "checkout", "departure", "adults", "guests", "roomType", "offer", "rate"].forEach(function (name) {
    var value = script.getAttribute("data-" + name.toLowerCase()) || script.getAttribute("data-" + name);
    if (value) params.set(name, value);
  });
  var frame = document.createElement("iframe");
  frame.src = host + "/widget?" + params.toString();
  frame.title = "Hotel booking";
  frame.loading = "lazy";
  frame.style.width = "100%";
  frame.style.minHeight = script.getAttribute("data-height") || "720px";
  frame.style.border = "0";
  frame.setAttribute("referrerpolicy", "no-referrer");
  mount.appendChild(frame);
})();
""";

    public static Dictionary<string, string> Labels(string lang) => NormalizeLang(lang) switch
    {
        "de" => Pack(
            "Aufenthalt buchen", "Wählen Sie Daten und Gäste. Der Preis kommt aus dem aktuellen Angebot.",
            "Anreise", "Abreise", "Gäste", "Sprache", "Preise prüfen", "Verfügbare Angebote",
            "pro Nacht", "Gesamt", "Gast", "Vorname", "Nachname", "E-Mail", "Telefon", "Hinweise",
            "Buchen", "Bestätigt", "Bestätigungscode", "Anfrage gesendet", "Das Hotel ist offline. Die Anfrage wird gespeichert.",
            "Sofortbuchung ist gerade nicht möglich.", "Keine Verfügbarkeit für diese Daten.", "Bitte Token angeben."),
        "es" => Pack(
            "Reserve su estancia", "Elija fechas y huéspedes. El precio sale de la oferta publicada.",
            "Llegada", "Salida", "Huéspedes", "Idioma", "Ver precios", "Ofertas disponibles",
            "por noche", "Total", "Huésped", "Nombre", "Apellido", "Correo", "Teléfono", "Notas",
            "Reservar", "Confirmada", "Código de confirmación", "Solicitud enviada", "El hotel está desconectado. La solicitud queda pendiente.",
            "La reserva inmediata no está disponible ahora.", "No hay disponibilidad para esas fechas.", "Indique el token."),
        "it" => Pack(
            "Prenota il soggiorno", "Scegliete date e ospiti. Il prezzo arriva dall'offerta pubblicata.",
            "Arrivo", "Partenza", "Ospiti", "Lingua", "Vedi prezzi", "Offerte disponibili",
            "a notte", "Totale", "Ospite", "Nome", "Cognome", "Email", "Telefono", "Note",
            "Prenota", "Confermata", "Codice di conferma", "Richiesta inviata", "L'hotel è offline. La richiesta resta in attesa.",
            "La prenotazione immediata non è disponibile ora.", "Nessuna disponibilità per queste date.", "Inserire il token."),
        _ => Pack(
            "Book your stay", "Choose dates and guests. The price comes from the published offer.",
            "Arrival", "Departure", "Guests", "Language", "See prices", "Available offers",
            "per night", "Total", "Guest", "First name", "Last name", "Email", "Phone", "Notes",
            "Book", "Confirmed", "Confirmation code", "Request sent", "The hotel is offline. The request is held until it reconnects.",
            "Instant booking is not available right now.", "No availability for those dates.", "A booking token is required.")
    };

    private static Dictionary<string, string> Pack(params string[] values)
    {
        string[] keys =
        [
            "title", "lead", "arrival", "departure", "guests", "language", "search", "offers",
            "night", "total", "guest", "firstName", "lastName", "email", "phone", "notes",
            "book", "confirmed", "code", "pending", "offlineHold", "offlineBook", "none", "token"
        ];
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < keys.Length; i++)
            map[keys[i]] = values[i];
        return map;
    }

    private static void Field(StringBuilder html, string id, string type, string label, string value)
    {
        html.Append("<label>").Append(Esc(label));
        html.Append("<input id=\"").Append(id).Append("\" name=\"").Append(id);
        html.Append("\" type=\"").Append(type).Append("\" value=\"").Append(Esc(value)).Append("\"");
        if (id == "guests")
            html.Append(" min=\"1\" max=\"20\"");
        html.Append("></label>");
    }

    private static string First(IQueryCollection query, params string[] names)
    {
        foreach (var name in names)
        {
            var value = query[name].ToString();
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }
        return "";
    }

    public static string Esc(string? value) => WebUtility.HtmlEncode(value ?? "");

    private static string Css() => """
:root { color-scheme: light; --ink:#1d2a33; --muted:#5b6b75; --line:#d5dee4; --bg:#f4f7f8; --card:#fff; --accent:#1f6f5b; }
* { box-sizing: border-box; }
body { margin:0; font:16px/1.45 system-ui, sans-serif; color:var(--ink); background:var(--bg); }
body.embed { background:#fff; }
.wrap { max-width:720px; margin:0 auto; padding:24px 16px 40px; }
h1 { margin:0 0 8px; font-size:1.6rem; }
.lead, .status { color:var(--muted); }
.card, .quote { background:var(--card); border:1px solid var(--line); border-radius:12px; padding:16px; margin:16px 0; }
form { display:grid; gap:12px; }
label { display:grid; gap:4px; font-size:.92rem; }
input, select, textarea, button { font:inherit; padding:10px 12px; border-radius:8px; border:1px solid var(--line); }
button { background:var(--accent); color:#fff; border-color:var(--accent); cursor:pointer; }
.quote { display:grid; gap:8px; }
.nights { color:var(--muted); font-size:.9rem; }
.price { font-weight:700; }
@media (min-width: 640px) { #stay { grid-template-columns: 1fr 1fr; } #stay button, #stay .span { grid-column: 1 / -1; } }
""";

    private static string PageScript() => """
(function () {
  var cfg = window.HD_WIDGET || {};
  var labels = cfg.labels || {};
  var token = cfg.token || "";
  var selected = null;
  var stay = document.getElementById("stay");
  var guest = document.getElementById("guest");
  var quotesEl = document.getElementById("quotes");
  var statusEl = document.getElementById("status");
  var doneEl = document.getElementById("done");
  function show(el, on) { el.hidden = !on; }
  function setStatus(text) { statusEl.textContent = text || ""; show(statusEl, !!text); }
  function authHeaders() {
    var headers = { "Accept": "application/json" };
    if (token) headers["Authorization"] = "Bearer " + token;
    return headers;
  }
  function money(amount, currency) {
    try { return new Intl.NumberFormat(cfg.lang || "en", { style: "currency", currency: currency || "EUR" }).format(amount); }
    catch (e) { return String(amount) + " " + (currency || "EUR"); }
  }
  document.getElementById("lang").addEventListener("change", function () {
    var url = new URL(window.location.href);
    url.searchParams.set("lang", this.value);
    window.location.replace(url.toString());
  });
  stay.addEventListener("submit", function (event) {
    event.preventDefault();
    selected = null;
    show(guest, false);
    show(doneEl, false);
    quotesEl.replaceChildren();
    if (!token) { setStatus(labels.token); return; }
    var params = new URLSearchParams({
      arrival: document.getElementById("arrival").value,
      departure: document.getElementById("departure").value,
      guests: document.getElementById("guests").value || "1",
      lang: cfg.lang || "en"
    });
    if (cfg.roomType) params.set("roomTypeId", cfg.roomType);
    if (cfg.offer) params.set("offerId", cfg.offer);
    setStatus("");
    fetch("/api/widget/quotes?" + params.toString(), { headers: authHeaders() })
      .then(function (response) { return response.json().then(function (body) { return { ok: response.ok, status: response.status, body: body }; }); })
      .then(function (result) {
        if (!result.ok) { setStatus(result.body && result.body.error ? result.body.error : labels.none); return; }
        var quotes = result.body.quotes || [];
        if (!quotes.length) { setStatus(labels.none); show(quotesEl, false); return; }
        show(quotesEl, true);
        quotes.forEach(function (quote) {
          var card = document.createElement("article");
          card.className = "quote";
          var title = document.createElement("strong");
          title.textContent = quote.offerName || quote.offerId;
          var meta = document.createElement("div");
          meta.className = "nights";
          meta.textContent = (quote.roomTypeName || quote.roomTypeId || "") + (quote.maxGuests ? " · ≤ " + quote.maxGuests : "");
          var nights = document.createElement("div");
          nights.className = "nights";
          nights.textContent = (quote.nights || []).map(function (night) { return night.date + " " + money(night.price, quote.currency); }).join(" · ");
          var total = document.createElement("div");
          total.className = "price";
          total.textContent = labels.total + ": " + money(quote.total, quote.currency);
          var button = document.createElement("button");
          button.type = "button";
          button.textContent = labels.book;
          button.addEventListener("click", function () {
            selected = { quote: quote, requestType: result.body.requestType, hotelOnline: result.body.hotelOnline };
            show(guest, true);
            guest.scrollIntoView({ behavior: "smooth", block: "start" });
          });
          card.appendChild(title);
          card.appendChild(meta);
          card.appendChild(nights);
          card.appendChild(total);
          card.appendChild(button);
          quotesEl.appendChild(card);
        });
        if (!result.body.hotelOnline && result.body.requestType === "booking")
          setStatus(labels.offlineBook);
      })
      .catch(function () { setStatus(labels.none); });
  });
  guest.addEventListener("submit", function (event) {
    event.preventDefault();
    if (!selected) return;
    var payload = {
      arrival: document.getElementById("arrival").value,
      departure: document.getElementById("departure").value,
      guests: Number(document.getElementById("guests").value || "1"),
      offerId: selected.quote.offerId,
      roomTypeId: selected.quote.roomTypeId,
      requestType: selected.requestType,
      firstName: document.getElementById("firstName").value,
      lastName: document.getElementById("lastName").value,
      email: document.getElementById("email").value,
      phone: document.getElementById("phone").value,
      notes: document.getElementById("notes").value
    };
    fetch("/api/widget/requests", {
      method: "POST",
      headers: Object.assign({ "Content-Type": "application/json" }, authHeaders()),
      body: JSON.stringify(payload)
    }).then(function (response) { return response.json().then(function (body) { return { ok: response.ok, status: response.status, body: body }; }); })
      .then(function (result) {
        show(guest, false);
        show(doneEl, true);
        doneEl.replaceChildren();
        var heading = document.createElement("h2");
        var detail = document.createElement("p");
        if (result.body && result.body.status === "confirmed") {
          heading.textContent = labels.confirmed;
          detail.textContent = labels.code + ": " + (result.body.confirmationCode || "");
        } else if (result.body && result.body.status === "pending_at_agent") {
          heading.textContent = labels.pending;
          detail.textContent = labels.offlineHold + " " + (result.body.requestId || "");
        } else if (result.status === 503) {
          heading.textContent = labels.offlineBook;
          detail.textContent = "";
        } else {
          heading.textContent = labels.pending;
          detail.textContent = (result.body && (result.body.status || result.body.error)) || "";
        }
        doneEl.appendChild(heading);
        doneEl.appendChild(detail);
      })
      .catch(function () { setStatus(labels.none); });
  });
  if (document.getElementById("arrival").value && document.getElementById("departure").value)
    stay.requestSubmit();
})();
""";
}
