using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace DashboardApi.Features.CmsAuth;

/// <summary>Fehler beim Tauschen des Autorisierungscodes; führt zu einer Fehlerseite mit Detail.</summary>
public sealed class CmsAuthException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>
/// Settings aus den Umgebungsvariablen (CmsAuth__*). Das Relay nutzt den OAuth-User-Flow der
/// GitHub App (wie der Referenz-Worker sveltia-cms-auth): Sveltias Sign-in liest zwingend das
/// Nutzerprofil (GET /user), das mit Installation-Tokens grundsätzlich nicht erreichbar ist.
/// </summary>
public sealed record CmsAuthSettings(string[] AllowedOrigins, string? ClientId, string? ClientSecret)
{
	public static CmsAuthSettings FromEnvironment() => new(
		ParseAllowedOrigins(Environment.GetEnvironmentVariable("CmsAuth__AllowedOrigins")),
		Environment.GetEnvironmentVariable("CmsAuth__GitHubClientId"),
		Environment.GetEnvironmentVariable("CmsAuth__GitHubClientSecret"));

	/// <summary>Kommagetrennte Hostnamen mit optionalem Wildcard `*` zu verankerten Regex-Quellen (`*` → `.+`, sonst escaped) — gleiche Regeln wie im Referenz-Worker.</summary>
	private static string[] ParseAllowedOrigins(string? raw) => (raw ?? "")
		.Split(',').Select(origin => origin.Trim()).Where(origin => origin.Length > 0)
		.Select(origin => $"^{Escape(origin).Replace("\\*", ".+")}$").ToArray();

	/// <summary>Escaping wie `escapeRegExp` im Referenz-Worker (nicht Regex.Escape, das mehr Zeichen behandelt).</summary>
	private static string Escape(string origin)
	{
		var builder = new StringBuilder(origin.Length + 8);
		foreach (var character in origin)
		{
			if ("^$\\.*+?()[]{}|".Contains(character)) builder.Append('\\');
			builder.Append(character);
		}
		return builder.ToString();
	}

	/// <summary>Der Token wird im Handshake-HTML ausgeliefert; ohne Opener-Origin-Allowlist darf er nicht ausgestellt werden.</summary>
	public bool IsConfigured => AllowedOrigins.Length > 0 &&
		!string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);

	public bool MatchesHostname(string hostname) => AllowedOrigins.Any(pattern => Regex.IsMatch(hostname, pattern));
}

/// <summary>GitHub-HTTP-Austausch für den OAuth-User-Flow (Code- und Refresh-Token-Tausch).</summary>
public static class GitHubOAuth
{
	private static readonly HttpClient Http = CreateClient();

	private static HttpClient CreateClient()
	{
		var client = new HttpClient();
		client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("liedertafel-dashboard-api", "1.0"));
		client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
		return client;
	}

	/// <summary>Tauscht einen Parameter-Tausch (Code oder Refresh-Token) gegen Token-Antwort-JSON.</summary>
	public static async Task<string> ExchangeAsync(Dictionary<string, string> parameters, CancellationToken cancellationToken)
	{
		HttpResponseMessage response;
		try
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, "https://github.com/login/oauth/access_token")
			{
				Content = new StringContent(JsonSerializer.Serialize(parameters), Encoding.UTF8, "application/json"),
			};
			response = await Http.SendAsync(request, cancellationToken);
		}
		catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !cancellationToken.IsCancellationRequested)
		{
			throw new CmsAuthException("GitHub ist nicht erreichbar; die Token-Anfrage ist fehlgeschlagen.", ex);
		}
		using (response)
		{
			var content = await response.Content.ReadAsStringAsync(cancellationToken);
			if (!response.IsSuccessStatusCode)
				throw new CmsAuthException($"GitHub hat die Token-Anfrage abgelehnt (HTTP {(int)response.StatusCode}).");
			return content;
		}
	}
}

/// <summary>Sveltia-Handshake als HTML und Refresh-Endpoint, exakt nach dem Referenz-Worker
/// sveltia-cms-auth: Auth-Redirect mit CSRF-Cookie, Callback-Tausch gegen Client-Secret,
/// Refresh-POST mit Origin-Prüfung.</summary>
public class CmsAuth(ILogger<CmsAuth> logger)
{
	private static readonly string BuildVersion = typeof(CmsAuth).Assembly
		.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
	private readonly Func<Dictionary<string, string>, CancellationToken, Task<string>> exchange = GitHubOAuth.ExchangeAsync;

	internal CmsAuth(ILogger<CmsAuth> logger, Func<Dictionary<string, string>, CancellationToken, Task<string>> exchange)
		: this(logger) => this.exchange = exchange;

	[Function("cms-auth")]
	public async Task<HttpResponseData> Run(
		[HttpTrigger(AuthorizationLevel.Function, "get", "post", "options", Route = "cms-auth/{action?}")] HttpRequestData request,
		CancellationToken cancellationToken)
	{
		// Der GitHub-Callback wird statisch auf /complete mit oauth_code weitergeleitet:
		// SWA reserviert den Query-Parameter code für seinen Functions-Proxy (#260).
		var action = request.Url.AbsolutePath.TrimEnd('/').Split('/').Last();
		var response = request.Method switch
		{
			"GET" when action is "complete" or "callback" => await CallbackAsync(request, cancellationToken),
			"GET" => await AuthAsync(request),
			"POST" => await RefreshAsync(request, cancellationToken),
			"OPTIONS" => Preflight(request),
			_ => MethodNotAllowed(request),
		};
		// Aus der ausgelieferten Assembly, nicht aus App-Settings: auch ohne HTML-Body prüfbar.
		response.Headers.Add("X-Cms-Auth-Build", BuildVersion);
		return response;
	}

	/// <summary>Erster Schritt: EasyAuth-Prüfung, dann Redirect zu GitHub mit CSRF-Cookie.</summary>
	private async Task<HttpResponseData> AuthAsync(HttpRequestData request)
	{
		var settings = CmsAuthSettings.FromEnvironment();
		var provider = request.Query["provider"];
		if (provider != "github")
		{
			// Echo des Backend-Namens, damit das CMS die Meldung annimmt statt ewig zu warten.
			var echo = provider != null && Regex.IsMatch(provider, "^[a-z-]+$") ? provider : "unknown";
			return ErrorPage(request, settings, "UNSUPPORTED_BACKEND", "Your Git backend is not supported by the authenticator.", echo);
		}

		var (allowed, userDetails) = ReadPrincipal(request);
		if (allowed) logger.LogInformation("CMS-Auth: Anfrage von {User}.", userDetails ?? "unbekannt");
		else logger.LogWarning("CMS-Auth: Zugriff verweigert für {User}.", userDetails ?? "unbekannt");
		if (!allowed)
			return ErrorPage(request, settings, "UNAUTHORIZED", "Diese Seite ist nur für angemeldete Redakteure (Rolle admin oder collaborator) verfügbar.", status: HttpStatusCode.Forbidden);

		var siteId = request.Query["site_id"];
		if (settings.AllowedOrigins.Length > 0 && !settings.MatchesHostname(siteId ?? ""))
			return ErrorPage(request, settings, "UNSUPPORTED_DOMAIN", "Your domain is not allowed to use the authenticator.");

		if (!settings.IsConfigured)
		{
			logger.LogError("CMS-Auth: CmsAuth__AllowedOrigins, CmsAuth__GitHubClientId oder CmsAuth__GitHubClientSecret fehlt.");
			return ErrorPage(request, settings, "MISCONFIGURED_CLIENT", "The GitHub App is not configured for the authenticator.");
		}

		// CSRF-Schutz: Zufallswert im Cookie und im state-Parameter; der Callback gleicht sie ab.
		var csrfToken = RandomNumberGenerator.GetHexString(32, lowercase: true);
		var redirect = $"https://github.com/login/oauth/authorize?client_id={Uri.EscapeDataString(settings.ClientId!)}&state={csrfToken}";
		var response = request.CreateResponse(HttpStatusCode.Found);
		response.Headers.Add("Location", redirect);
		// Cookie läuft in 10 Minuten ab; SameSite=Lax stellt sicher, dass der Browser ihn nach dem
		// GitHub-Redirect mitsendet.
		response.Headers.Add("Set-Cookie", $"csrf-token=github_{csrfToken}; HttpOnly; Path=/; Max-Age=600; SameSite=Lax; Secure");
		response.Headers.Add("Cache-Control", "no-store");
		return response;
	}

	/// <summary>Zweiter Schritt: GitHub leitet mit `code` und `state` zurück; beides gegen das Cookie prüfen und den Code gegen das Client-Secret tauschen.</summary>
	private async Task<HttpResponseData> CallbackAsync(HttpRequestData request, CancellationToken cancellationToken)
	{
		var settings = CmsAuthSettings.FromEnvironment();
		var code = request.Query["oauth_code"];
		var state = request.Query["state"];
		if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state))
			return ErrorPage(request, settings, "AUTH_CODE_REQUEST_FAILED", "Der Autorisierungscode fehlt. Bitte den Anmeldevorgang erneut starten.");

		var csrfCookie = ReadCsrfToken(request);
		if (string.IsNullOrEmpty(csrfCookie) || state != csrfCookie)
			return ErrorPage(request, settings, "CSRF_DETECTED", "Möglicher CSRF-Angriff erkannt; der Anmeldevorgang wurde abgebrochen.");

		var (allowed, userDetails) = ReadPrincipal(request);
		if (!allowed)
			return ErrorPage(request, settings, "UNAUTHORIZED", "Diese Seite ist nur für angemeldete Redakteure (Rolle admin oder collaborator) verfügbar.", status: HttpStatusCode.Forbidden);

		if (!settings.IsConfigured)
		{
			logger.LogError("CMS-Auth: CmsAuth__AllowedOrigins, CmsAuth__GitHubClientId oder CmsAuth__GitHubClientSecret fehlt.");
			return ErrorPage(request, settings, "MISCONFIGURED_CLIENT", "The GitHub App is not configured for the authenticator.");
		}

		string exchange;
		try
		{
			exchange = await this.exchange(new Dictionary<string, string>
			{
				["code"] = code,
				["client_id"] = settings.ClientId!,
				["client_secret"] = settings.ClientSecret!,
			}, cancellationToken);
		}
		catch (OperationCanceledException) { throw; }
		catch (Exception ex)
		{
			logger.LogError(ex, "CMS-Auth: Tausch des Autorisierungscodes ist fehlgeschlagen.");
			// Die Meldung enthält keine Secrets (Statuscodes, Parse- und Netzfehler); der eigene
			// Fehlercode ist Sveltia unbekannt und zeigt deshalb die Roh-Meldung — wichtig, weil es
			// hier keinen Log-Zugriff gibt.
			return ErrorPage(request, settings, "CMS_TOKEN_MINT_FAILED", $"Anfrage des Zugriffs-Tokens fehlgeschlagen: {ex.Message}");
		}

		JsonDocument document;
		try { document = JsonDocument.Parse(exchange); }
		catch (JsonException)
		{
			return ErrorPage(request, settings, "CMS_TOKEN_MINT_FAILED", "Die Antwort von GitHub zum Zugriffs-Token ist kein gültiges JSON.");
		}
		using (document)
		{
			var root = document.RootElement;
			var token = root.TryGetProperty("access_token", out var tokenElement) && tokenElement.ValueKind == JsonValueKind.String ? tokenElement.GetString() : null;
			var refreshToken = root.TryGetProperty("refresh_token", out var refreshElement) && refreshElement.ValueKind == JsonValueKind.String ? refreshElement.GetString() : null;
			var error = root.TryGetProperty("error", out var errorElement) && errorElement.ValueKind == JsonValueKind.String ? errorElement.GetString() : null;
			if (token == null && error == null)
				return ErrorPage(request, settings, "CMS_TOKEN_MINT_FAILED", "Die Antwort von GitHub enthält keinen Zugriffs-Token.");
			if (error != null)
			{
				logger.LogWarning("CMS-Auth: GitHub hat die Autorisierung abgelehnt: {Error}.", error);
				return ErrorPage(request, settings, "CMS_TOKEN_MINT_FAILED", $"GitHub hat die Autorisierung abgelehnt: {error}");
			}
			logger.LogInformation("CMS-Auth: Zugriffs-Token für {User} ausgestellt.", userDetails ?? "unbekannt");
			return SuccessPage(request, settings, token!, refreshToken);
		}
	}

	/// <summary>Sveltia tauscht das ablaufende User-Access-Token (8 Stunden) per POST mit dem Refresh-Token; das Secret verbleibt serverseitig. Antwort wird unverändert durchgereicht.</summary>
	private async Task<HttpResponseData> RefreshAsync(HttpRequestData request, CancellationToken cancellationToken)
	{
		var settings = CmsAuthSettings.FromEnvironment();
		var corsHeaders = GetCorsHeaders(request, settings);
		if (corsHeaders == null)
			return JsonResponse(request, HttpStatusCode.Forbidden, new { error = "unsupported_domain" }, null);

		string? body;
		try { body = await new StreamReader(request.Body).ReadToEndAsync(cancellationToken); }
		catch (OperationCanceledException) { throw; }

		string? refreshToken = null;
		string? grantType = null;
		try
		{
			using var json = JsonDocument.Parse(body ?? "");
			grantType = json.RootElement.TryGetProperty("grant_type", out var grantElement) && grantElement.ValueKind == JsonValueKind.String ? grantElement.GetString() : null;
			refreshToken = json.RootElement.TryGetProperty("refresh_token", out var refreshElement) && refreshElement.ValueKind == JsonValueKind.String ? refreshElement.GetString() : null;
		}
		catch (JsonException) { /* fällt auf invalid_request durch */ }

		if (grantType != "refresh_token" || string.IsNullOrEmpty(refreshToken))
			return JsonResponse(request, HttpStatusCode.BadRequest, new { error = "invalid_request" }, corsHeaders);

		if (!settings.IsConfigured)
			return JsonResponse(request, HttpStatusCode.InternalServerError, new { error = "misconfigured_client" }, corsHeaders);

		var passthrough = await exchange(new Dictionary<string, string>
		{
			["grant_type"] = "refresh_token",
			["refresh_token"] = refreshToken!,
			["client_id"] = settings.ClientId!,
			["client_secret"] = settings.ClientSecret!,
		}, cancellationToken);
		// GitHub meldet ungültige Refresh-Tokens mit 200 und einer `error`-Eigenschaft, die das CMS
		// verarbeitet; deshalb wird das Ergebnis unverändert durchgereicht.
		return JsonTextResponse(request, HttpStatusCode.OK, passthrough, corsHeaders);
	}

	private static string? ReadCsrfToken(HttpRequestData request)
	{
		if (!request.Headers.TryGetValues("Cookie", out var headers)) return null;
		// Ein Header enthält mehrere Cookies; EasyAuth darf vor dem CSRF-Cookie stehen.
		var values = headers
			.SelectMany(header => header.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			.Select(cookie => cookie.Split('=', 2))
			.Where(parts => parts.Length == 2 && parts[0] == "csrf-token")
			.Select(parts => parts[1]).ToArray();
		// Gleichnamige Cookies mit unterschiedlichen Paths/Domains sind mehrdeutig.
		if (values.Length != 1) return null;
		var match = Regex.Match(values[0], @"\Agithub_([0-9a-f]{32})\z");
		return match.Success ? match.Groups[1].Value : null;
	}

	/// <summary>CORS für den Token-Endpoint: Der Origin-Header ist von Nicht-Browser-Clients fälschbar, deshalb autorisiert das Refresh-Token selbst — die Allowlist stoppt nur fremde Websites.</summary>
	private static Dictionary<string, string>? GetCorsHeaders(HttpRequestData request, CmsAuthSettings settings)
	{
		var origin = request.Headers.TryGetValues("Origin", out var values) ? values.FirstOrDefault() : null;
		if (origin == null) return null;
		string hostname;
		try { hostname = new Uri(origin).Host; }
		catch (UriFormatException) { return null; }
		if (hostname.Length == 0 || (settings.AllowedOrigins.Length > 0 && !settings.MatchesHostname(hostname)))
			return null;
		return new Dictionary<string, string>
		{
			["Access-Control-Allow-Origin"] = origin,
			["Access-Control-Allow-Credentials"] = "true",
			["Access-Control-Allow-Methods"] = "POST",
			["Access-Control-Allow-Headers"] = "Accept, Content-Type",
			["Access-Control-Max-Age"] = "86400",
			["Vary"] = "Origin",
		};
	}

	private static HttpResponseData Preflight(HttpRequestData request)
	{
		var settings = CmsAuthSettings.FromEnvironment();
		var corsHeaders = GetCorsHeaders(request, settings);
		var response = request.CreateResponse(HttpStatusCode.NoContent);
		foreach (var (name, value) in corsHeaders ?? new Dictionary<string, string>()) response.Headers.Add(name, value);
		return response;
	}

	private static HttpResponseData MethodNotAllowed(HttpRequestData request)
	{
		var response = request.CreateResponse(HttpStatusCode.MethodNotAllowed);
		response.Headers.Add("Allow", "GET, POST, OPTIONS");
		response.Headers.Add("Cache-Control", "no-store");
		return response;
	}

	/// <summary>X-MS-CLIENT-PRINCIPAL (base64-JSON) lesen; erlaubt nur die Rollen admin und collaborator.</summary>
	private static (bool Allowed, string? UserDetails) ReadPrincipal(HttpRequestData request)
	{
		var raw = request.Headers.TryGetValues("X-MS-CLIENT-PRINCIPAL", out var values) ? values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) : null;
		if (raw == null) return (false, null);
		byte[] bytes;
		try { bytes = Convert.FromBase64String(raw); }
		catch (FormatException) { return (false, null); }
		try
		{
			using var document = JsonDocument.Parse(bytes);
			var details = document.RootElement.TryGetProperty("userDetails", out var detailsElement) && detailsElement.ValueKind == JsonValueKind.String ? detailsElement.GetString() : null;
			var allowed = document.RootElement.TryGetProperty("userRoles", out var rolesElement) && rolesElement.ValueKind == JsonValueKind.Array &&
				rolesElement.EnumerateArray().Any(role => role.ValueKind == JsonValueKind.String && role.GetString() is "admin" or "collaborator");
			return (allowed, details);
		}
		catch (JsonException) { return (false, null); }
	}

	/// <summary>Fehlerseite mit gespiegeltem Provider; ohne Token.</summary>
	private static HttpResponseData ErrorPage(HttpRequestData request, CmsAuthSettings settings, string errorCode, string error, string provider = "github", HttpStatusCode status = HttpStatusCode.OK) =>
		RenderHandshakePage(request, settings, $"authorizing:{provider}", $"authorization:{provider}:error:{Serialize(new { provider, error, errorCode })}", hasToken: false, status);

	private static HttpResponseData SuccessPage(HttpRequestData request, CmsAuthSettings settings, string token, string? refreshToken) =>
		RenderHandshakePage(request, settings, "authorizing:github", $"authorization:github:success:{Serialize(new { provider = "github", token, refreshToken })}", hasToken: true);

	private static HttpResponseData JsonResponse(HttpRequestData request, HttpStatusCode status, object body, Dictionary<string, string>? corsHeaders) =>
		JsonTextResponse(request, status, JsonSerializer.Serialize(body, JsonOptions), corsHeaders);

	private static HttpResponseData JsonTextResponse(HttpRequestData request, HttpStatusCode status, string json, Dictionary<string, string>? corsHeaders)
	{
		var response = request.CreateResponse(status);
		response.Headers.Add("Content-Type", "application/json; charset=utf-8");
		response.Headers.Add("Cache-Control", "no-store");
		foreach (var (name, value) in corsHeaders ?? new Dictionary<string, string>()) response.Headers.Add(name, value);
		response.WriteString(json);
		return response;
	}

	/// <summary>Serialisierung wie `serialize` im Referenz-Worker: JSON mit `<` als `\u003c`, damit Inline-Script sicher bleibt.</summary>
	private static string Serialize(object? value) => JsonSerializer.Serialize(value, JsonOptions).Replace("<", "\\u003c", StringComparison.Ordinal);

	private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

	private static HttpResponseData RenderHandshakePage(HttpRequestData request, CmsAuthSettings settings, string handshake, string message, bool hasToken, HttpStatusCode status = HttpStatusCode.OK)
	{
		var html = Template
			.Replace("%TRUSTED_PATTERNS%", Serialize(settings.AllowedOrigins))
			.Replace("%HAS_TOKEN%", Serialize(hasToken))
			.Replace("%HANDSHAKE%", Serialize(handshake))
			.Replace("%MESSAGE%", Serialize(message));
		var response = request.CreateResponse(status);
		response.Headers.Add("Content-Type", "text/html; charset=utf-8");
		response.Headers.Add("Cache-Control", "no-store");
		response.Headers.Add("Set-Cookie", "csrf-token=deleted; HttpOnly; Max-Age=0; Path=/; SameSite=Lax; Secure");
		response.WriteString(html);
		return response;
	}

	private const string Template = """
		      <!doctype html><html><head><title>CMS-Anmeldung – Liedertafel</title></head><body>
		      <!-- cms-auth build v7 (oauth + status + self-close) -->
		      <div id="cms-auth-status" style="font-family:system-ui,sans-serif;padding:16px;font-size:16px;color:#111;background:#fff">Anmeldung läuft… (v7)</div>
		      <script>
		        (() => {
		          const note = (text) => {
		            const status = document.getElementById('cms-auth-status');

		            if (status) status.textContent = text;
		          };
		          const trustedPatterns = %TRUSTED_PATTERNS%;
		          const hasToken = %HAS_TOKEN%;
		          const handshake = %HANDSHAKE%;
		          const message = %MESSAGE%;

		          const isTrusted = (origin) => {
		            try {
		              const { hostname } = new URL(origin);

		              return trustedPatterns.some((pattern) => new RegExp(pattern).test(hostname));
		            } catch {
		              return false;
		            }
		          };

		          if (!window.opener) {
		            note('Fehler (v7): Dieses Fenster hat keine Verbindung zum CMS-Fenster. Bitte schließen und die Anmeldung im CMS erneut starten.');

		            return;
		          }

		          window.addEventListener('message', ({ data, origin }) => {
		            if (data !== handshake) {
		              return;
		            }

		            // Anders als site_id, das der Aufrufer angibt, wird die Herkunft einer Message vom
		            // Browser gesetzt und ist vom Sender nicht fälschbar — der einzige verlässliche
		            // Hinweis darauf, wer dieses Popup geöffnet hat. Ein Fehler trägt kein Geheimnis,
		            // wird deshalb immer durchgereicht, damit der Anmeldebildschirm informativ bleibt.
		            if (hasToken && trustedPatterns.length && !isTrusted(origin)) {
		              note('Fehler: Die Herkunft des CMS-Fensters ist nicht erlaubt.');

		              return;
		            }

		            note('Verbunden — Ergebnis wird an das CMS übergeben…');
		            window.opener?.postMessage(message, origin);
		            // Sveltia schließt das Popup selbst; auf Mobilgeräten gelingt das nicht immer —
		            // deshalb schließt sich das Fenster nach kurzer Wartezeit auch selbst.
		            setTimeout(() => window.close(), 1500);
		          });
		          window.opener?.postMessage(handshake, '*');
		        })();
		      </script></body></html>
		""";
}
