using System.Text.Json;
using System.Text.RegularExpressions;

namespace DashboardApi.Features.Content;

public sealed record CatalogField(string Name, string Label, string Type, bool Required, string? Pattern = null, string? Message = null, CatalogField[]? Fields = null);

public sealed record CatalogImages(string Directory, string Stored, string Display, int MaxBytes);

/// <summary>Singleton: einzige Datei des Bereichs, die nur bearbeitet, nie angelegt oder gelöscht wird.</summary>
public sealed record CatalogCollection(string Label, string Directory, CatalogField[] Fields, string? Singleton = null, CatalogImages? Images = null);

/// <summary>
/// Der Feldkatalog liegt nur einmal im Repository (src/dashboard/src/lib/content/catalog.json) und
/// ist hier als Ressource eingebettet: UI und Endpoint validieren gegen dieselben Definitionen.
/// </summary>
public static class ContentCatalog
{
	public static readonly IReadOnlyDictionary<string, CatalogCollection> Collections = Load();

	/// <summary>Der Bildordner der Chronik (der Bereich mit Bildern im Katalog).</summary>
	public static CatalogImages Images => Collections.Values.Single(c => c.Images != null).Images!;

	private static Dictionary<string, CatalogCollection> Load()
	{
		using var stream = typeof(ContentCatalog).Assembly.GetManifestResourceStream("content-catalog.json")
			?? throw new InvalidOperationException("Der eingebettete Feldkatalog fehlt.");
		return JsonSerializer.Deserialize<Dictionary<string, CatalogCollection>>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
	}

	/// <summary>Liefert die erste Verletzung des Katalogs oder null. Unbekannte Felder sind erlaubt.</summary>
	public static string? Validate(CatalogField[] fields, IReadOnlyDictionary<string, object?> values)
	{
		foreach (var field in fields)
		{
			values.TryGetValue(field.Name, out var value);
			if (value is null || value is "")
			{
				if (field.Required) return $"{field.Label} ist ein Pflichtfeld.";
				continue;
			}
			switch (field.Type)
			{
				case "string":
					if (value is not string text) return $"{field.Label} muss ein Text sein.";
					if (field.Pattern != null && !Regex.IsMatch(text, field.Pattern)) return field.Message ?? $"{field.Label} hat ein ungültiges Format.";
					break;
				case "integer":
					if (value is not long) return $"{field.Label} muss eine ganze Zahl sein.";
					break;
				case "list":
					if (value is not List<object?> items) return $"{field.Label} muss eine Liste sein.";
					foreach (var item in items)
					{
						if (item is not Dictionary<string, object?> map) return $"{field.Label} enthält einen ungültigen Eintrag.";
						if (Validate(field.Fields ?? [], map) is { } problem) return $"{field.Label}: {problem}";
					}
					break;
			}
		}
		return null;
	}
}
