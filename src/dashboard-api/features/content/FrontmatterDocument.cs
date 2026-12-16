using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace DashboardApi.Features.Content;

/// <summary>
/// Markdown-Datei mit YAML-Frontmatter. Geschrieben wird blockweise: Nur die Zeilen der geänderten
/// Schlüssel werden ersetzt, alles andere (auch unbekannte Felder und Kommentare) bleibt wie es war.
/// </summary>
public sealed partial class FrontmatterDocument
{
	[GeneratedRegex(@"\A(\uFEFF?---\r?\n)(.*?)(^---[ \t]*(?:\r?\n|\z))", RegexOptions.Singleline | RegexOptions.Multiline)]
	private static partial Regex Envelope();

	private readonly string opening;
	private readonly string closing;
	private readonly string newline;
	private string yaml;
	private string rest;

	private FrontmatterDocument(string opening, string yaml, string closing, string rest)
	{
		this.opening = opening;
		this.yaml = yaml;
		this.closing = closing;
		this.rest = rest;
		newline = opening.EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
	}

	public static FrontmatterDocument Parse(string text)
	{
		var match = Envelope().Match(text);
		if (!match.Success) throw new ContentException("Die Datei hat keinen gültigen Frontmatter-Block.", 422);
		return new(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value, text[match.Length..]);
	}

	public static FrontmatterDocument Empty() => new("---\n", "", "---\n", "");

	/// <summary>Markdown-Inhalt ohne führende Leerzeilen, mit LF-Zeilenenden.</summary>
	public string Body => rest.Replace("\r\n", "\n").TrimStart('\n');

	public void SetBody(string body)
	{
		var trimmed = body.Replace("\r\n", "\n").Trim('\n');
		rest = trimmed.Length == 0 ? "" : ("\n" + trimmed + "\n").Replace("\n", newline);
	}

	public override string ToString() => opening + yaml + closing + rest;

	public Dictionary<string, object?> Fields() => Entries().ToDictionary(e => e.Key, e => ToValue(e.Value), StringComparer.Ordinal);

	/// <summary>Setzt ein Feld; null oder "" entfernt es.</summary>
	public void Set(string key, object? value)
	{
		var entries = Entries().OrderBy(e => e.Line).ToList();
		var lines = Regex.Split(yaml, @"(?<=\n)").Where(line => line.Length > 0).ToList();
		var replacement = value is null or "" ? "" : Emit(key, value, 0).Replace("\n", newline);
		var index = entries.FindIndex(e => e.Key == key);
		if (index < 0)
		{
			yaml += replacement;
			return;
		}
		var start = entries[index].Line;
		var end = index + 1 < entries.Count ? entries[index + 1].Line : lines.Count;
		// Leer- und Kommentarzeilen vor dem nächsten Schlüssel gehören nicht zum ersetzten Wert.
		while (end - 1 > start && (lines[end - 1].Trim().Length == 0 || lines[end - 1].StartsWith('#'))) end--;
		yaml = string.Concat(lines.Take(start)) + replacement + string.Concat(lines.Skip(end));
	}

	private List<(string Key, YamlNode Value, int Line)> Entries()
	{
		var stream = new YamlStream();
		try { stream.Load(new StringReader(yaml)); }
		catch (YamlException) { throw new ContentException("Das Frontmatter der Datei ist kein gültiges YAML.", 422); }
		if (stream.Documents.Count == 0) return [];
		if (stream.Documents[0].RootNode is not YamlMappingNode root)
			throw new ContentException("Das Frontmatter der Datei hat nicht die erwartete Struktur.", 422);
		var entries = root.Children.Select(pair => (Key: ((YamlScalarNode)pair.Key).Value ?? "", pair.Value, Line: (int)pair.Key.Start.Line - 1)).ToList();
		if (entries.Select(e => e.Line).Distinct().Count() != entries.Count)
			throw new ContentException("Das Frontmatter der Datei hat nicht die erwartete Struktur.", 422);
		return entries;
	}

	private static object? ToValue(YamlNode node) => node switch
	{
		YamlMappingNode map => map.Children.ToDictionary(p => ((YamlScalarNode)p.Key).Value ?? "", p => ToValue(p.Value), StringComparer.Ordinal),
		YamlSequenceNode sequence => sequence.Children.Select(ToValue).ToList(),
		YamlScalarNode { Style: ScalarStyle.Plain } scalar => scalar.Value switch
		{
			null or "" or "~" or "null" => null,
			"true" => true,
			"false" => false,
			{ } text when long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) => number,
			{ } text => text,
		},
		YamlScalarNode scalar => scalar.Value,
		_ => null,
	};

	/// <summary>Wandelt Request-JSON in dieselben Typen um, die <see cref="Fields"/> liefert.</summary>
	public static object? FromJson(JsonElement element) => element.ValueKind switch
	{
		JsonValueKind.String => element.GetString(),
		JsonValueKind.Number => element.TryGetInt64(out var number) ? number : element.GetDouble(),
		JsonValueKind.True => true,
		JsonValueKind.False => false,
		JsonValueKind.Array => element.EnumerateArray().Select(FromJson).ToList(),
		JsonValueKind.Object => element.EnumerateObject().ToDictionary(p => p.Name, p => FromJson(p.Value), StringComparer.Ordinal),
		_ => null,
	};

	private static string Emit(string key, object? value, int depth)
	{
		var indent = new string(' ', depth * 2);
		var name = Regex.IsMatch(key, @"\A[A-Za-z0-9_-]+\z") ? key : Scalar(key);
		switch (value)
		{
			case Dictionary<string, object?> { Count: > 0 } map:
				return $"{indent}{name}:\n" + string.Concat(map.Select(p => Emit(p.Key, p.Value, depth + 1)));
			case List<object?> { Count: > 0 } list:
				var builder = new StringBuilder($"{indent}{name}:\n");
				foreach (var item in list)
				{
					if (item is Dictionary<string, object?> { Count: > 0 } entry)
					{
						var block = string.Concat(entry.Select(p => Emit(p.Key, p.Value, depth + 2)));
						builder.Append(indent).Append("  - ").Append(block[((depth + 2) * 2)..]);
					}
					else builder.Append(indent).Append("  - ").Append(Scalar(item)).Append('\n');
				}
				return builder.ToString();
			default:
				return $"{indent}{name}: {Scalar(value)}\n";
		}
	}

	private static string Scalar(object? value) => value switch
	{
		null => "null",
		bool flag => flag ? "true" : "false",
		long or double => Convert.ToString(value, CultureInfo.InvariantCulture)!,
		Dictionary<string, object?> => "{}",
		List<object?> => "[]",
		_ => Quote(value.ToString()!),
	};

	private static string Quote(string text)
	{
		var builder = new StringBuilder("\"");
		foreach (var c in text)
		{
			builder.Append(c switch
			{
				'"' => "\\\"",
				'\\' => "\\\\",
				'\n' => "\\n",
				'\r' => "\\r",
				'\t' => "\\t",
				_ when char.IsControl(c) || c is '\u2028' or '\u2029' => $"\\u{(int)c:x4}",
				_ => c.ToString(),
			});
		}
		return builder.Append('"').ToString();
	}
}
