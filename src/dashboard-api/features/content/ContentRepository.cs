using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DashboardApi.Features.Content;

public sealed class ContentException(string message, int status = 400) : Exception(message)
{
	public HttpStatusCode Status { get; } = (HttpStatusCode)status;
}

public sealed record RepoEntry(string Name, string Sha);
public sealed record RepoFile(byte[] Content, string Sha);
public sealed record CommitPerson(string Name, string Email);

/// <summary>Zugriff auf die Inhalte im Repository (Branch main).</summary>
public interface IContentRepository
{
	Task<IReadOnlyList<RepoEntry>> ListAsync(string directory, CancellationToken ct);
	Task<RepoFile?> GetAsync(string path, CancellationToken ct);
	/// <summary>Committet eine Datei; ohne sha wird sie neu angelegt. Liefert den neuen Blob-Sha.</summary>
	Task<string> PutAsync(string path, byte[] content, string? sha, string message, CommitPerson author, CancellationToken ct);
	Task DeleteAsync(string path, string sha, string message, CommitPerson author, CancellationToken ct);
	Task<CommitPerson> ResolveAuthorAsync(string login, CancellationToken ct);
}

public sealed record GitHubAppSettings(string? ClientId, string? PrivateKey)
{
	public static GitHubAppSettings FromEnvironment() => new(
		Environment.GetEnvironmentVariable("GitHubApp__ClientId"),
		Environment.GetEnvironmentVariable("GitHubApp__PrivateKey"));
}

/// <summary>GitHub-REST-Zugriff mit einem Installation-Token der GitHub App.</summary>
public sealed class GitHubContentRepository(HttpClient http, GitHubAppSettings settings) : IContentRepository
{
	private const string Repository = "JakobFerdinand/liedertafel";
	private const string Branch = "main";
	private const string Conflict = "Der Stand auf GitHub hat sich inzwischen geändert. Bitte neu laden und die Änderung erneut vornehmen.";

	private readonly SemaphoreSlim gate = new(1, 1);
	private string? token;
	private DateTimeOffset tokenExpires;

	public async Task<IReadOnlyList<RepoEntry>> ListAsync(string directory, CancellationToken ct)
	{
		using var json = await SendAsync(HttpMethod.Get, ContentsUrl(directory) + "?ref=" + Branch, null, ct)
			?? throw new ContentException("Der Inhaltsordner wurde im Repository nicht gefunden.", 502);
		return json.RootElement.EnumerateArray()
			.Where(e => e.GetProperty("type").GetString() == "file")
			.Select(e => new RepoEntry(e.GetProperty("name").GetString()!, e.GetProperty("sha").GetString()!))
			.ToList();
	}

	public async Task<RepoFile?> GetAsync(string path, CancellationToken ct)
	{
		using var json = await SendAsync(HttpMethod.Get, ContentsUrl(path) + "?ref=" + Branch, null, ct);
		if (json == null) return null;
		var content = json.RootElement.GetProperty("content").GetString()!.Replace("\n", "");
		return new(Convert.FromBase64String(content), json.RootElement.GetProperty("sha").GetString()!);
	}

	public async Task<string> PutAsync(string path, byte[] content, string? sha, string message, CommitPerson author, CancellationToken ct)
	{
		var body = Commit(message, sha, author);
		body["content"] = Convert.ToBase64String(content);
		using var json = await SendAsync(HttpMethod.Put, ContentsUrl(path), body, ct)
			?? throw new ContentException("Das Repository ist für die GitHub-App nicht erreichbar.", 502);
		return json.RootElement.GetProperty("content").GetProperty("sha").GetString()!;
	}

	public async Task DeleteAsync(string path, string sha, string message, CommitPerson author, CancellationToken ct)
	{
		using var json = await SendAsync(HttpMethod.Delete, ContentsUrl(path), Commit(message, sha, author), ct)
			?? throw new ContentException(Conflict, 409);
	}

	/// <summary>Die Noreply-Adresse mit numerischer ID verknüpft den Commit mit dem GitHub-Profil.</summary>
	public async Task<CommitPerson> ResolveAuthorAsync(string login, CancellationToken ct)
	{
		using var json = await SendAsync(HttpMethod.Get, "users/" + Uri.EscapeDataString(login), null, ct)
			?? throw new ContentException("Dein GitHub-Konto wurde nicht gefunden.", 403);
		var user = json.RootElement;
		var canonical = user.GetProperty("login").GetString()!;
		var name = user.TryGetProperty("name", out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString()! : canonical;
		return new(name, $"{user.GetProperty("id").GetInt64()}+{canonical}@users.noreply.github.com");
	}

	private static Dictionary<string, object> Commit(string message, string? sha, CommitPerson author)
	{
		var person = new { name = author.Name, email = author.Email };
		var body = new Dictionary<string, object> { ["message"] = message, ["branch"] = Branch, ["author"] = person, ["committer"] = person };
		if (sha != null) body["sha"] = sha;
		return body;
	}

	private static string ContentsUrl(string path) => $"repos/{Repository}/contents/" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

	/// <summary>null bei 404; Konflikte und Ausfälle werden zu verständlichen Fehlern.</summary>
	private async Task<JsonDocument?> SendAsync(HttpMethod method, string url, object? body, CancellationToken ct, string? bearer = null)
	{
		bearer ??= await TokenAsync(ct);
		using var request = new HttpRequestMessage(method, "https://api.github.com/" + url);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
		request.Headers.UserAgent.Add(new ProductInfoHeaderValue("liedertafel-dashboard-api", "1.0"));
		request.Headers.Accept.ParseAdd("application/vnd.github+json");
		request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
		if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
		HttpResponseMessage response;
		try { response = await http.SendAsync(request, ct); }
		catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
		{
			throw new ContentException("GitHub ist nicht erreichbar. Bitte später erneut versuchen.", 502);
		}
		using (response)
		{
			if (response.StatusCode == HttpStatusCode.NotFound) return null;
			if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity) throw new ContentException(Conflict, 409);
			if (!response.IsSuccessStatusCode)
				throw new ContentException($"GitHub hat die Anfrage abgelehnt (HTTP {(int)response.StatusCode}).", 502);
			return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
		}
	}

	private async Task<string> TokenAsync(CancellationToken ct)
	{
		await gate.WaitAsync(ct);
		try
		{
			if (token != null && tokenExpires > DateTimeOffset.UtcNow.AddMinutes(5)) return token;
			var jwt = CreateJwt();
			using var installation = await SendAsync(HttpMethod.Get, $"repos/{Repository}/installation", null, ct, jwt)
				?? throw new ContentException("Die GitHub-App ist nicht auf dem Repository installiert.", 503);
			using var access = await SendAsync(HttpMethod.Post, $"app/installations/{installation.RootElement.GetProperty("id").GetInt64()}/access_tokens", null, ct, jwt)
				?? throw new ContentException("Die GitHub-App konnte kein Zugriffs-Token ausstellen.", 502);
			tokenExpires = access.RootElement.GetProperty("expires_at").GetDateTimeOffset();
			return token = access.RootElement.GetProperty("token").GetString()!;
		}
		finally { gate.Release(); }
	}

	private string CreateJwt()
	{
		if (string.IsNullOrWhiteSpace(settings.ClientId) || string.IsNullOrWhiteSpace(settings.PrivateKey))
			throw new ContentException("Die Inhaltsverwaltung ist in dieser Umgebung nicht eingerichtet.", 503);
		using var rsa = RSA.Create();
		try
		{
			// Das Deployment legt den PEM-Schlüssel base64-kodiert in einer Zeile ab.
			var key = settings.PrivateKey.Trim();
			if (!key.StartsWith("-----", StringComparison.Ordinal)) key = Encoding.ASCII.GetString(Convert.FromBase64String(key));
			rsa.ImportFromPem(key);
		}
		catch (Exception ex) when (ex is FormatException or ArgumentException or CryptographicException)
		{
			throw new ContentException("Der private Schlüssel der GitHub-App ist ungültig.", 503);
		}
		var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		var unsigned = Encode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" })) + "." +
			Encode(JsonSerializer.SerializeToUtf8Bytes(new { iat = now - 60, exp = now + 540, iss = settings.ClientId }));
		return unsigned + "." + Encode(rsa.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
	}

	private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
