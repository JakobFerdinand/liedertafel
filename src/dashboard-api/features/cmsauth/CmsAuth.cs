using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace DashboardApi.Features.CmsAuth;

/// <summary>Fehler beim Minten des GitHub Installation-Tokens; führt zur Fehlerseite TOKEN_REQUEST_FAILED.</summary>
public sealed class CmsAuthException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>Settings aus den Umgebungsvariablen (CmsAuth__*), konsistent zum Portal-verwalteten App-Setting.</summary>
public sealed record CmsAuthSettings(string[] AllowedOrigins, string? GitHubAppId, string? GitHubInstallationId, string? GitHubPrivateKey)
{
	public static CmsAuthSettings FromEnvironment() => new(
		ParseAllowedOrigins(Environment.GetEnvironmentVariable("CmsAuth__AllowedOrigins")),
		Environment.GetEnvironmentVariable("CmsAuth__GitHubAppId"),
		Environment.GetEnvironmentVariable("CmsAuth__GitHubInstallationId"),
		Environment.GetEnvironmentVariable("CmsAuth__GitHubPrivateKey"));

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
		!string.IsNullOrWhiteSpace(GitHubAppId) && !string.IsNullOrWhiteSpace(GitHubInstallationId) && !string.IsNullOrWhiteSpace(GitHubPrivateKey);

	public bool MatchesHostname(string hostname) => AllowedOrigins.Any(pattern => Regex.IsMatch(hostname, pattern));

	internal string PrivateKeyPem => (GitHubPrivateKey ?? "").Replace("\\n", "\n", StringComparison.Ordinal);
}

/// <summary>
/// Mints GitHub App Installation-Tokens (RS256-JWT → POST /app/installations/{id}/access_tokens)
/// und hält sie im Memory, bis fünf Minuten vor Ablauf (GitHub: eine Stunde gültig).
/// </summary>
public sealed class GitHubAppTokenProvider
{
	private sealed record InstallationToken(string Value, DateTimeOffset ExpiresAt);
	private static readonly HttpClient Http = CreateClient();
	private readonly SemaphoreSlim gate = new(1, 1);
	private InstallationToken? cached;

	private static HttpClient CreateClient()
	{
		var client = new HttpClient();
		client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("liedertafel-dashboard-api", "1.0"));
		client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
		client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
		return client;
	}

	public async Task<string> GetInstallationTokenAsync(CmsAuthSettings settings, CancellationToken cancellationToken)
	{
		EnsureConfigured(settings);
		await gate.WaitAsync(cancellationToken);
		try
		{
			if (cached is { } entry && entry.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(5)) return entry.Value;
			cached = await MintAsync(settings, cancellationToken);
			return cached.Value;
		}
		finally { gate.Release(); }
	}

	private static void EnsureConfigured(CmsAuthSettings settings)
	{
		if (string.IsNullOrWhiteSpace(settings.GitHubAppId) || string.IsNullOrWhiteSpace(settings.GitHubInstallationId) || string.IsNullOrWhiteSpace(settings.GitHubPrivateKey))
			throw new CmsAuthException("CmsAuth__GitHubAppId, CmsAuth__GitHubInstallationId oder CmsAuth__GitHubPrivateKey ist nicht gesetzt.");
		if (settings.AllowedOrigins.Length == 0)
			throw new CmsAuthException("CmsAuth__AllowedOrigins ist nicht gesetzt; ohne Opener-Origin-Allowlist wird kein Token ausgestellt.");
	}

	private static async Task<InstallationToken> MintAsync(CmsAuthSettings settings, CancellationToken cancellationToken)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, $"https://api.github.com/app/installations/{settings.GitHubInstallationId}/access_tokens");
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateJwt(settings));
		HttpResponseMessage response;
		try { response = await Http.SendAsync(request, cancellationToken); }
		catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !cancellationToken.IsCancellationRequested)
		{
			throw new CmsAuthException("GitHub ist nicht erreichbar; die Installation-Token-Anfrage ist fehlgeschlagen.", ex);
		}
		using (response)
		{
			var content = await response.Content.ReadAsStringAsync(cancellationToken);
			if (!response.IsSuccessStatusCode)
				throw new CmsAuthException($"GitHub hat das Minten des Installation-Tokens abgelehnt (HTTP {(int)response.StatusCode}).");
			return Parse(content);
		}
	}

	private static InstallationToken Parse(string content)
	{
		JsonDocument document;
		try { document = JsonDocument.Parse(content); }
		catch (JsonException ex) { throw new CmsAuthException("Die Antwort von GitHub zum Installation-Token ist kein gültiges JSON.", ex); }
		using (document)
		{
			var token = document.RootElement.TryGetProperty("token", out var tokenElement) && tokenElement.ValueKind == JsonValueKind.String ? tokenElement.GetString() : null;
			if (string.IsNullOrEmpty(token))
				throw new CmsAuthException("Die Antwort von GitHub enthält kein Installation-Token.");
			// GitHub lässt Tokens eine Stunde laufen; ohne expires_at wird dieser Wert angenommen.
			var expiresAt = document.RootElement.TryGetProperty("expires_at", out var expiresElement) && expiresElement.ValueKind == JsonValueKind.String &&
				DateTimeOffset.TryParse(expiresElement.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
				? parsed : DateTimeOffset.UtcNow.AddMinutes(55);
			return new(token, expiresAt);
		}
	}

	/// <summary>RS256-JWT mit iss = App-ID, iat = jetzt − 60 s und exp = jetzt + 9 Minuten
	/// (Spanne 600 s, GitHub-Doku-Obergrenze), signiert mit dem PEM-Privatschlüssel.</summary>
	internal static string CreateJwt(CmsAuthSettings settings)
	{
		var now = DateTimeOffset.UtcNow;
		var header = Encode(new { alg = "RS256", typ = "JWT" });
		var payload = Encode(new { iss = settings.GitHubAppId, iat = now.AddSeconds(-60).ToUnixTimeSeconds(), exp = now.AddSeconds(540).ToUnixTimeSeconds() });
		var input = $"{header}.{payload}";
		byte[] signature;
		try
		{
			using var rsa = RSA.Create();
			rsa.ImportFromPem(settings.PrivateKeyPem);
			signature = rsa.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
		}
		catch (Exception ex) when (ex is FormatException or ArgumentException or CryptographicException)
		{
			throw new CmsAuthException("Der private Schlüssel der GitHub App ist kein gültiges PEM.", ex);
		}
		return $"{input}.{EncodeSignature(signature)}";
	}

	/// <summary>Base64url für die rohe Signatur. Wichtig: nicht über `Encode` laufen lassen —
	/// System.Text.Json serialisiert ein `byte[]` als Base64-String, das wäre eine doppelte
	/// Kodierung und GitHub könnte das JWT nicht dekodieren.</summary>
	private static string EncodeSignature(byte[] signature) => Convert.ToBase64String(signature).TrimEnd('=').Replace('+', '-').Replace('/', '_');

	private static string Encode(object value) => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Sveltia-Handshake als HTML, exakt nach dem Referenz-Worker sveltia-cms-auth (outputHTML).</summary>
public class CmsAuth(GitHubAppTokenProvider tokens, ILogger<CmsAuth> logger)
{
	[Function("cms-auth")]
	public async Task<HttpResponseData> Run(
		[HttpTrigger(AuthorizationLevel.Function, "get", "post", Route = "cms-auth")] HttpRequestData request,
		CancellationToken cancellationToken)
	{
		if (!string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase))
		{
			logger.LogWarning("CMS-Auth: Methode {Method} abgelehnt.", request.Method);
			var notAllowed = request.CreateResponse(HttpStatusCode.MethodNotAllowed);
			notAllowed.Headers.Add("Allow", "GET");
			notAllowed.Headers.Add("Cache-Control", "no-store");
			return notAllowed;
		}

		// Settings einmal pro Request lesen und an den Token-Provider durchreichen.
		var settings = CmsAuthSettings.FromEnvironment();

		// Sveltia sendet den Backend-Namen; nur `github` wird unterstützt. Der Name wird im Fehler
		// zurückgespiegelt, damit das CMS die Meldung annimmt statt ewig zu warten.
		var provider = request.Query["provider"];
		if (provider != "github")
		{
			var echo = provider != null && Regex.IsMatch(provider, "^[a-z-]+$") ? provider : "unknown";
			return ErrorPage(request, settings, "UNSUPPORTED_BACKEND", "Your Git backend is not supported by the authenticator.", echo);
		}

		// EasyAuth-Pflicht: wie bei den Pageview-Endpunkten nur admin/collaborator; die Fehlerseite
		// enthält bewusst keinen Token. Sonst 403-artiger Status, gleiche Handshake-Fehlerform.
		var (allowed, userDetails) = ReadPrincipal(request);
		if (allowed) logger.LogInformation("CMS-Auth: Anfrage von {User}.", userDetails ?? "unbekannt");
		else logger.LogWarning("CMS-Auth: Zugriff verweigert für {User}.", userDetails ?? "unbekannt");
		if (!allowed)
			return ErrorPage(request, settings, "UNAUTHORIZED", "Diese Seite ist nur für angemeldete Redakteure (Rolle admin oder collaborator) verfügbar.", status: HttpStatusCode.Forbidden);

		// Wie im Referenz-Worker: mit konfigurierter Allowlist muss der site_id-Hostname passen.
		var siteId = request.Query["site_id"];
		if (settings.AllowedOrigins.Length > 0 && !settings.MatchesHostname(siteId ?? ""))
			return ErrorPage(request, settings, "UNSUPPORTED_DOMAIN", "Your domain is not allowed to use the authenticator.");

		if (!settings.IsConfigured)
		{
			logger.LogError("CMS-Auth: CmsAuth__AllowedOrigins, CmsAuth__GitHubAppId, CmsAuth__GitHubInstallationId oder CmsAuth__GitHubPrivateKey fehlt.");
			return ErrorPage(request, settings, "MISCONFIGURED_CLIENT", "The GitHub App is not configured for the authenticator.");
		}

		string token;
		try { token = await tokens.GetInstallationTokenAsync(settings, cancellationToken); }
		catch (OperationCanceledException) { throw; }
		catch (Exception ex)
		{
			logger.LogError(ex, "CMS-Auth: Minten des GitHub Installation-Tokens ist fehlgeschlagen.");
			// Die Ausnahmemeldung enthält keine Secrets (Statuscodes, Parse- und Netzfehler). Der
			// eigene Fehlercode ist Sveltia unbekannt und zeigt deshalb die Roh-Meldung statt einer
			// allgemeinen Übersetzung — wichtig, weil es hier keinen Log-Zugriff gibt.
			return ErrorPage(request, settings, "CMS_TOKEN_MINT_FAILED", $"Anfrage des Installation-Tokens fehlgeschlagen: {ex.Message}");
		}
		logger.LogInformation("CMS-Auth: Installation-Token für {User} ausgestellt.", userDetails ?? "unbekannt");
		return SuccessPage(request, settings, token);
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

	private static HttpResponseData SuccessPage(HttpRequestData request, CmsAuthSettings settings, string token) =>
		RenderHandshakePage(request, settings, "authorizing:github", $"authorization:github:success:{Serialize(new { provider = "github", token })}", hasToken: true);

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
		response.WriteString(html);
		return response;
	}

	private const string Template = """
		      <!doctype html><html><body><script>
		        (() => {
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

		          window.addEventListener('message', ({ data, origin }) => {
		            if (data !== handshake) {
		              return;
		            }

		            // Anders als site_id, das der Aufrufer angibt, wird die Herkunft einer Message vom
		            // Browser gesetzt und ist vom Sender nicht fälschbar — der einzige verlässliche
		            // Hinweis darauf, wer dieses Popup geöffnet hat. Ein Fehler trägt kein Geheimnis,
		            // wird deshalb immer durchgereicht, damit der Anmeldebildschirm informativ bleibt.
		            if (hasToken && trustedPatterns.length && !isTrusted(origin)) {
		              return;
		            }

		            window.opener?.postMessage(message, origin);
		          });
		          window.opener?.postMessage(handshake, '*');
		        })();
		      </script></body></html>
		""";
}
