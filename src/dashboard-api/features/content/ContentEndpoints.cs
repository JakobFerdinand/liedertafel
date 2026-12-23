using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace DashboardApi.Features.Content;

public sealed record ContentDocument(string File, string Sha, Dictionary<string, object?> Fields, string Body);

/// <summary>Angemeldeter Redakteur aus X-MS-CLIENT-PRINCIPAL; nur die Rollen admin und collaborator.</summary>
public static class Editor
{
	public static string RequireLogin(HttpRequestData request)
	{
		var raw = request.Headers.TryGetValues("X-MS-CLIENT-PRINCIPAL", out var values) ? values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) : null;
		if (raw == null) throw new ContentException("Bitte zuerst anmelden.", 401);
		string? provider = null, login = null;
		var allowed = false;
		try
		{
			using var json = JsonDocument.Parse(Convert.FromBase64String(raw));
			var root = json.RootElement;
			provider = root.TryGetProperty("identityProvider", out var p) ? p.GetString() : null;
			login = root.TryGetProperty("userDetails", out var u) ? u.GetString() : null;
			allowed = root.TryGetProperty("userRoles", out var roles) && roles.ValueKind == JsonValueKind.Array &&
				roles.EnumerateArray().Any(r => r.GetString() is "admin" or "collaborator");
		}
		catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException) { throw new ContentException("Bitte zuerst anmelden.", 401); }
		if (!allowed || provider != "github" || login == null || !Regex.IsMatch(login, @"\A[A-Za-z0-9-]{1,39}\z"))
			throw new ContentException("Diese Funktion ist nur für Redakteure (Rolle admin oder collaborator) verfügbar.", 403);
		return login;
	}
}

internal static class ContentHttp
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
	private const int MaxRequestCharacters = 8_000_000;

	/// <summary>Antwortet immer mit JSON, auch bei unerwarteten Fehlern.</summary>
	public static async Task<HttpResponseData> Run(HttpRequestData request, ILogger logger, Func<string, Task<object>> action, CancellationToken ct)
	{
		object body;
		var status = HttpStatusCode.OK;
		try { body = await action(Editor.RequireLogin(request)); }
		catch (ContentException ex) { status = ex.Status; body = new { error = ex.Message }; }
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			logger.LogError(ex, "Inhaltsverwaltung: unerwarteter Fehler.");
			status = HttpStatusCode.InternalServerError;
			body = new { error = "Unerwarteter Fehler in der Inhaltsverwaltung." };
		}
		var response = request.CreateResponse(status);
		response.Headers.Add("Content-Type", "application/json; charset=utf-8");
		response.Headers.Add("Cache-Control", "no-store");
		await response.WriteStringAsync(JsonSerializer.Serialize(body, JsonOptions), ct);
		return response;
	}

	/// <summary>Verlangt application/json: Fremde Seiten können das nicht ohne CORS-Preflight senden.</summary>
	public static async Task<JsonElement> ReadJsonAsync(HttpRequestData request, CancellationToken ct)
	{
		if (!request.Headers.TryGetValues("Content-Type", out var types) || !types.Any(t => t.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)))
			throw new ContentException("Die Anfrage muss als application/json gesendet werden.", 415);
		using var reader = new StreamReader(request.Body, Encoding.UTF8);
		var text = await reader.ReadToEndAsync(ct);
		if (text.Length > MaxRequestCharacters) throw new ContentException("Die Datei ist zu groß.", 413);
		try
		{
			using var json = JsonDocument.Parse(text);
			return json.RootElement.ValueKind == JsonValueKind.Object ? json.RootElement.Clone() : throw new ContentException("Ungültige Anfrage.");
		}
		catch (JsonException) { throw new ContentException("Ungültige Anfrage."); }
	}

	public static string? Text(JsonElement body, string name) =>
		body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

public class Content(IContentRepository repository, ILogger<Content> logger)
{
	[Function("content")]
	public Task<HttpResponseData> Run(
		[HttpTrigger(AuthorizationLevel.Function, "get", "post", "put", "delete", Route = "content/{collection}/{file?}")] HttpRequestData request,
		string collection,
		string? file,
		CancellationToken cancellationToken) => ContentHttp.Run(request, logger, async login =>
	{
		if (!ContentCatalog.Collections.TryGetValue(collection, out var definition))
			throw new ContentException("Unbekannter Inhaltsbereich.", 404);
		if (string.IsNullOrEmpty(file)) file = null;
		return (request.Method.ToUpperInvariant(), file) switch
		{
			("GET", null) => await ListAsync(definition, cancellationToken),
			("GET", not null) => await ReadAsync(definition, file, cancellationToken),
			("POST", null) => await CreateAsync(request, collection, definition, login, cancellationToken),
			("PUT", not null) => await UpdateAsync(request, collection, definition, file, login, cancellationToken),
			("DELETE", not null) => await DeleteAsync(request, collection, definition, file, login, cancellationToken),
			_ => throw new ContentException("Diese Aktion wird nicht unterstützt.", 405),
		};
	}, cancellationToken);

	private static string PathOf(CatalogCollection definition, string file) =>
		Regex.IsMatch(file, @"\A[\p{L}\p{M}\p{N}_-][\p{L}\p{M}\p{N}_.-]{0,150}\.md\z") && !file.Contains("..")
			? $"{definition.Directory}/{file}"
			: throw new ContentException("Ungültiger Dateiname.");

	private static ContentDocument Document(string file, string sha, FrontmatterDocument document) => new(file, sha, document.Fields(), document.Body);

	private async Task<object> ListAsync(CatalogCollection definition, CancellationToken ct)
	{
		var entries = (await repository.ListAsync(definition.Directory, ct)).Where(e => e.Name.EndsWith(".md", StringComparison.Ordinal)).ToList();
		using var parallel = new SemaphoreSlim(6);
		var items = await Task.WhenAll(entries.Select(async entry =>
		{
			await parallel.WaitAsync(ct);
			try
			{
				var stored = await repository.GetAsync($"{definition.Directory}/{entry.Name}", ct);
				if (stored == null) return null;
				try
				{
					var document = FrontmatterDocument.Parse(Encoding.UTF8.GetString(stored.Content));
					return new { file = entry.Name, sha = stored.Sha, fields = document.Fields(), error = (string?)null };
				}
				// Eine kaputte Datei darf nicht die ganze Liste blockieren.
				catch (ContentException ex) { return new { file = entry.Name, sha = stored.Sha, fields = new Dictionary<string, object?>(), error = (string?)ex.Message }; }
			}
			finally { parallel.Release(); }
		}));
		return new { items = items.Where(i => i != null).ToArray() };
	}

	private async Task<RepoFile> ExistingAsync(string path, CancellationToken ct) =>
		await repository.GetAsync(path, ct) ?? throw new ContentException("Der Eintrag wurde nicht gefunden. Vielleicht wurde er inzwischen gelöscht.", 404);

	private async Task<object> ReadAsync(CatalogCollection definition, string file, CancellationToken ct)
	{
		var stored = await ExistingAsync(PathOf(definition, file), ct);
		return Document(file, stored.Sha, FrontmatterDocument.Parse(Encoding.UTF8.GetString(stored.Content)));
	}

	/// <summary>Übernimmt nur die gesendeten Felder und den gesendeten Inhalt und prüft das Ergebnis.</summary>
	private static void Apply(CatalogCollection definition, FrontmatterDocument document, JsonElement body)
	{
		if (body.TryGetProperty("fields", out var fields))
		{
			if (fields.ValueKind != JsonValueKind.Object) throw new ContentException("Ungültige Anfrage.");
			foreach (var field in fields.EnumerateObject()) document.Set(field.Name, FrontmatterDocument.FromJson(field.Value));
		}
		if (ContentHttp.Text(body, "body") is { } markdown) document.SetBody(markdown);
		if (ContentCatalog.Validate(definition.Fields, document.Fields()) is { } problem) throw new ContentException(problem, 422);
	}

	private static void RequireMutableList(CatalogCollection definition)
	{
		if (definition.Singleton != null) throw new ContentException("Die Gliederung kann nur bearbeitet werden.", 405);
	}

	private async Task<object> CreateAsync(HttpRequestData request, string collection, CatalogCollection definition, string login, CancellationToken ct)
	{
		RequireMutableList(definition);
		var body = await ContentHttp.ReadJsonAsync(request, ct);
		var file = ContentHttp.Text(body, "file") ?? throw new ContentException("Der Dateiname fehlt.");
		var path = PathOf(definition, file);
		if (await repository.GetAsync(path, ct) != null)
			throw new ContentException("Es gibt bereits einen Eintrag mit diesem Datum und Titel.", 409);
		var document = FrontmatterDocument.Empty();
		Apply(definition, document, body);
		var author = await repository.ResolveAuthorAsync(login, ct);
		var sha = await repository.PutAsync(path, Encoding.UTF8.GetBytes(document.ToString()), null, $"docs(content): create {collection}/{file}", author, ct);
		logger.LogInformation("Inhalt {Path} von {User} angelegt.", path, login);
		return Document(file, sha, document);
	}

	private async Task<object> UpdateAsync(HttpRequestData request, string collection, CatalogCollection definition, string file, string login, CancellationToken ct)
	{
		var path = PathOf(definition, file);
		var body = await ContentHttp.ReadJsonAsync(request, ct);
		var expected = ContentHttp.Text(body, "sha") ?? throw new ContentException("Der erwartete Stand fehlt.");
		var stored = await ExistingAsync(path, ct);
		if (stored.Sha != expected)
			throw new ContentException("Der Eintrag wurde inzwischen von jemand anderem geändert. Bitte neu laden und die Änderung erneut vornehmen.", 409);
		var original = Encoding.UTF8.GetString(stored.Content);
		var document = FrontmatterDocument.Parse(original);
		Apply(definition, document, body);
		var updated = document.ToString();
		if (updated == original) return Document(file, stored.Sha, document);
		var author = await repository.ResolveAuthorAsync(login, ct);
		var sha = await repository.PutAsync(path, Encoding.UTF8.GetBytes(updated), stored.Sha, $"docs(content): update {collection}/{file}", author, ct);
		logger.LogInformation("Inhalt {Path} von {User} geändert.", path, login);
		return Document(file, sha, document);
	}

	private async Task<object> DeleteAsync(HttpRequestData request, string collection, CatalogCollection definition, string file, string login, CancellationToken ct)
	{
		RequireMutableList(definition);
		var path = PathOf(definition, file);
		var body = await ContentHttp.ReadJsonAsync(request, ct);
		var expected = ContentHttp.Text(body, "sha") ?? throw new ContentException("Der erwartete Stand fehlt.");
		var stored = await ExistingAsync(path, ct);
		if (stored.Sha != expected)
			throw new ContentException("Der Eintrag wurde inzwischen geändert. Bitte neu laden, bevor du ihn löschst.", 409);
		var author = await repository.ResolveAuthorAsync(login, ct);
		await repository.DeleteAsync(path, stored.Sha, $"docs(content): delete {collection}/{file}", author, ct);
		logger.LogInformation("Inhalt {Path} von {User} gelöscht.", path, login);
		return new { deleted = file };
	}
}

public class ContentImages(IContentRepository repository, ILogger<ContentImages> logger)
{
	public static string Directory => ContentCatalog.Images.Directory;

	[Function("content-images")]
	public Task<HttpResponseData> Run(
		[HttpTrigger(AuthorizationLevel.Function, "post", Route = "content-images")] HttpRequestData request,
		CancellationToken cancellationToken) => ContentHttp.Run(request, logger, async login =>
	{
		var body = await ContentHttp.ReadJsonAsync(request, cancellationToken);
		var name = ContentHttp.Text(body, "name") ?? "";
		if (!Regex.IsMatch(name, @"\A[\p{L}\p{M}\p{N}_-][\p{L}\p{M}\p{N}_.-]{0,150}\.(?i:jpe?g|png|gif|webp)\z") || name.Contains(".."))
			throw new ContentException("Erlaubt sind Bilder im Format JPG, PNG, GIF oder WebP.");
		byte[] bytes;
		try { bytes = Convert.FromBase64String(ContentHttp.Text(body, "contentBase64") ?? ""); }
		catch (FormatException) { throw new ContentException("Das Bild wurde nicht korrekt übertragen."); }
		if (bytes.Length == 0) throw new ContentException("Das Bild ist leer.");
		if (bytes.Length > ContentCatalog.Images.MaxBytes) throw new ContentException("Das Bild ist größer als 5 MB.", 413);
		var path = $"{Directory}/{name}";
		if (await repository.GetAsync(path, cancellationToken) != null)
			throw new ContentException("Ein Bild mit diesem Namen existiert bereits. Bitte die Datei umbenennen.", 409);
		var author = await repository.ResolveAuthorAsync(login, cancellationToken);
		await repository.PutAsync(path, bytes, null, $"docs(content): add image {name}", author, cancellationToken);
		logger.LogInformation("Bild {Path} von {User} hochgeladen.", path, login);
		return new { path = $"{ContentCatalog.Images.Stored}{name}" };
	}, cancellationToken);
}
