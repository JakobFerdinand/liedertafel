using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DashboardApi.Features.Content;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging.Abstractions;

static class ContentChecks
{
	private const string HistoryDirectory = "src/website/src/content/history";
	private const string Original = "---\ndate: \"1906-03-14\"\n# Kommentar bleibt\ntitle: \"Alt\"\nlegacy:\n  - a\n  - b\nimage: ./img/x.jpg\n---\n\nText mit Umlaut ä.\nZweite Zeile.\n";

	public static async Task RunAsync(Action<bool, string> check)
	{
		var repository = new FakeRepository();
		var content = new Content(repository, NullLogger<Content>.Instance);
		var images = new ContentImages(repository, NullLogger<ContentImages>.Instance);
		var path = $"{HistoryDirectory}/1906-03-14_alt.md";
		repository.Seed(path, Original);

		async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseData Response)> Read(Task<HttpResponseData> action)
		{
			var response = await action;
			response.Body.Position = 0;
			using var json = await JsonDocument.ParseAsync(response.Body);
			return (response.StatusCode, json.RootElement.Clone(), response);
		}
		Task<(HttpStatusCode Status, JsonElement Body, HttpResponseData Response)> Call(string method, string collection, string? file, object? body = null, string? role = "collaborator") =>
			Read(content.Run(Message(method, body, role), collection, file, default));

		var anonymous = await Call("GET", "history", null, role: null);
		check(anonymous.Status == HttpStatusCode.Unauthorized && anonymous.Body.GetProperty("error").GetString()!.Length > 0, "content rejects anonymous requests with a JSON error");
		var guest = await Call("PUT", "history", "1906-03-14_alt.md", new { sha = "x" }, "authenticated");
		check(guest.Status == HttpStatusCode.Forbidden && repository.Commits.Count == 0, "content rejects users without an editor role");
		check((await Call("GET", "history", null, role: "admin")).Status == HttpStatusCode.OK, "admins may read content");

		var list = await Call("GET", "history", null);
		var item = list.Body.GetProperty("items")[0];
		check(item.GetProperty("file").GetString() == "1906-03-14_alt.md" && item.GetProperty("fields").GetProperty("title").GetString() == "Alt", "content list exposes file and fields");
		var read = await Call("GET", "history", "1906-03-14_alt.md");
		var sha = read.Body.GetProperty("sha").GetString()!;
		check(read.Body.GetProperty("body").GetString() == "Text mit Umlaut ä.\nZweite Zeile.\n" && read.Body.GetProperty("fields").GetProperty("legacy").GetArrayLength() == 2 &&
			read.Response.Headers.GetValues("Cache-Control").Single() == "no-store", "content read returns the full document without caching");

		var saved = await Call("PUT", "history", "1906-03-14_alt.md", new { sha, fields = new { title = "Neu: \"Titel\"", subtitle = "Unter" } });
		check(saved.Status == HttpStatusCode.OK && repository.Text(path) == Original.Replace("title: \"Alt\"", "title: \"Neu: \\\"Titel\\\"\"").Replace("image: ./img/x.jpg\n", "image: ./img/x.jpg\nsubtitle: \"Unter\"\n"),
			"saving changes only the edited fields and keeps unknown fields, comments and body");
		var commit = repository.Commits[^1];
		check(commit.Author == new CommitPerson("Eva Editor", "42+eva@users.noreply.github.com") && commit.Message.Contains("history/1906-03-14_alt.md"), "commit carries the signed-in editor as author");

		var stale = await Call("PUT", "history", "1906-03-14_alt.md", new { sha, fields = new { title = "Zu spät" } });
		check(stale.Status == HttpStatusCode.Conflict && stale.Body.GetProperty("error").GetString()!.Contains("neu laden") && !repository.Text(path).Contains("Zu spät"), "a stale state is reported as an understandable conflict");

		sha = saved.Body.GetProperty("sha").GetString()!;
		var commits = repository.Commits.Count;
		var unchanged = await Call("PUT", "history", "1906-03-14_alt.md", new { sha, fields = new { } });
		check(unchanged.Status == HttpStatusCode.OK && repository.Commits.Count == commits, "saving without changes creates no commit");
		var invalid = await Call("PUT", "history", "1906-03-14_alt.md", new { sha, fields = new { date = "März 1906" } });
		check(invalid.Status == HttpStatusCode.UnprocessableEntity && repository.Commits.Count == commits, "values violating the field catalog are not committed");
		var removed = await Call("PUT", "history", "1906-03-14_alt.md", new { sha, fields = new { subtitle = (string?)null }, body = "Neuer Text" });
		check(removed.Status == HttpStatusCode.OK && !repository.Text(path).Contains("subtitle") && repository.Text(path).EndsWith("---\n\nNeuer Text\n"), "cleared optional fields are removed and the body is replaced");

		var created = await Call("POST", "events", null, new { file = "2027-01-01-neujahr.md", fields = new { date = "2027-01-01", name = "Neujahr", location = "Mining" }, body = "Hallo" });
		check(created.Status == HttpStatusCode.OK && repository.Text("src/website/src/content/events/2027-01-01-neujahr.md") == "---\ndate: \"2027-01-01\"\nname: \"Neujahr\"\nlocation: \"Mining\"\n---\n\nHallo\n", "events can be created");
		var duplicate = await Call("POST", "events", null, new { file = "2027-01-01-neujahr.md", fields = new { date = "2027-01-01", name = "Neujahr", location = "Mining" } });
		check(duplicate.Status == HttpStatusCode.Conflict, "creating never overwrites an existing file");
		check((await Call("POST", "events", null, new { file = "../escape.md", fields = new { } })).Status == HttpStatusCode.BadRequest, "file names cannot leave the collection folder");
		var deleted = await Call("DELETE", "events", "2027-01-01-neujahr.md", new { sha = created.Body.GetProperty("sha").GetString() });
		check(deleted.Status == HttpStatusCode.OK && !repository.Files.ContainsKey("src/website/src/content/events/2027-01-01-neujahr.md"), "entries can be deleted");

		var groupsPath = "src/website/src/content/history-groups/geschichte.md";
		repository.Seed(groupsPath, "---\ngroups:\n  - title: \"Gründerzeit\"\n    from: 1897\n    color: red\n---\n");
		var groups = await Call("GET", "history-groups", "geschichte.md");
		var groupsSaved = await Call("PUT", "history-groups", "geschichte.md", new { sha = groups.Body.GetProperty("sha").GetString(), fields = new { groups = new[] { new { title = "Anfang", from = 1897, color = "red" } } } });
		check(groupsSaved.Status == HttpStatusCode.OK && repository.Text(groupsPath) == "---\ngroups:\n  - title: \"Anfang\"\n    from: 1897\n    color: \"red\"\n---\n", "outline entries keep unknown keys");
		check((await Call("DELETE", "history-groups", "geschichte.md", new { sha = "x" })).Status == HttpStatusCode.MethodNotAllowed, "the outline cannot be deleted");
		check((await Call("POST", "history-groups", null, new { file = "zweite.md", fields = new { groups = Array.Empty<object>() } })).Status == HttpStatusCode.MethodNotAllowed, "the outline cannot be created a second time");
		check(ContentCatalog.Collections.Where(c => c.Value.Singleton != null).Select(c => (c.Key, c.Value.Singleton)).SequenceEqual([("history-groups", "geschichte.md")]), "the catalog declares the outline as the only singleton");
		check(ContentCatalog.Images.Directory == "src/website/src/content/history/img" && ContentCatalog.Images.Stored == "./img/" && ContentCatalog.Images.MaxBytes == 5 * 1024 * 1024, "the catalog declares the image rules");

		var upload = await Read(images.Run(Message("POST", new { name = "1906_foto.jpg", contentBase64 = Convert.ToBase64String([1, 2, 3]) }, "admin"), default));
		check(upload.Status == HttpStatusCode.OK && upload.Body.GetProperty("path").GetString() == "./img/1906_foto.jpg" && repository.Files[$"{ContentImages.Directory}/1906_foto.jpg"].SequenceEqual(new byte[] { 1, 2, 3 }), "images are committed to the chronik image folder");
		var script = await Read(images.Run(Message("POST", new { name = "x.svg", contentBase64 = "AQID" }, "admin"), default));
		check(script.Status == HttpStatusCode.BadRequest, "only raster image types are accepted");
		var plain = Message("POST", new { }, "admin", "text/plain");
		check((await Read(images.Run(plain, default))).Status == HttpStatusCode.UnsupportedMediaType, "writes require a JSON content type");

		await CheckGitHubClient(check);
	}

	private static async Task CheckGitHubClient(Action<bool, string> check)
	{
		using var rsa = RSA.Create(2048);
		var handler = new FakeGitHub();
		var key = Convert.ToBase64String(Encoding.ASCII.GetBytes(rsa.ExportRSAPrivateKeyPem()));
		var client = new GitHubContentRepository(new HttpClient(handler), new("Iv1.test", key));
		var author = await client.ResolveAuthorAsync("eva", default);
		check(author == new CommitPerson("eva", "42+Eva@users.noreply.github.com") || author == new CommitPerson("Eva", "42+Eva@users.noreply.github.com"), "author uses the id-based noreply address");
		await client.PutAsync("a/ä.md", [1], "old", "msg", author, default);
		using var payload = JsonDocument.Parse(handler.PutBody!);
		check(payload.RootElement.GetProperty("author").GetProperty("email").GetString() == author.Email &&
			payload.RootElement.GetProperty("committer").GetProperty("email").GetString() == author.Email &&
			payload.RootElement.GetProperty("sha").GetString() == "old" && payload.RootElement.GetProperty("branch").GetString() == "main", "commit payload sets author and committer");
		check(handler.TokenRequests == 1, "installation token is reused");
		handler.PutStatus = HttpStatusCode.Conflict;
		try { await client.PutAsync("a.md", [1], "old", "msg", author, default); check(false, "conflict expected"); }
		catch (ContentException ex) { check(ex.Status == HttpStatusCode.Conflict, "GitHub conflicts surface as 409"); }
		var unconfigured = new GitHubContentRepository(new HttpClient(handler), new(null, null));
		try { await unconfigured.GetAsync("a.md", default); check(false, "configuration error expected"); }
		catch (ContentException ex) { check(ex.Status == HttpStatusCode.ServiceUnavailable, "missing app settings answer 503"); }
	}

	private static Request Message(string method, object? body, string? role, string contentType = "application/json")
	{
		var request = new Request("content", method);
		if (role != null)
			request.Headers.Add("X-MS-CLIENT-PRINCIPAL", Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { identityProvider = "github", userDetails = "eva", userRoles = new[] { "anonymous", role } })));
		if (body != null)
		{
			request.Headers.Add("Content-Type", contentType);
			request.BodyStream.Write(JsonSerializer.SerializeToUtf8Bytes(body));
			request.BodyStream.Position = 0;
		}
		return request;
	}

	private sealed class FakeRepository : IContentRepository
	{
		public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
		public List<(string Message, CommitPerson Author)> Commits { get; } = [];
		public void Seed(string path, string text) => Files[path] = Encoding.UTF8.GetBytes(text);
		public string Text(string path) => Encoding.UTF8.GetString(Files[path]);
		private static string Sha(byte[] content) => Convert.ToHexStringLower(SHA1.HashData(content));
		public Task<IReadOnlyList<RepoEntry>> ListAsync(string directory, CancellationToken ct) => Task.FromResult<IReadOnlyList<RepoEntry>>(
			Files.Where(f => f.Key.StartsWith(directory + "/", StringComparison.Ordinal) && !f.Key[(directory.Length + 1)..].Contains('/'))
				.Select(f => new RepoEntry(f.Key[(directory.Length + 1)..], Sha(f.Value))).ToList());
		public Task<RepoFile?> GetAsync(string path, CancellationToken ct) => Task.FromResult(Files.TryGetValue(path, out var content) ? new RepoFile(content, Sha(content)) : null);
		public Task<string> PutAsync(string path, byte[] content, string? sha, string message, CommitPerson author, CancellationToken ct)
		{
			Files[path] = content;
			Commits.Add((message, author));
			return Task.FromResult(Sha(content));
		}
		public Task DeleteAsync(string path, string sha, string message, CommitPerson author, CancellationToken ct)
		{
			Files.Remove(path);
			Commits.Add((message, author));
			return Task.CompletedTask;
		}
		public Task<CommitPerson> ResolveAuthorAsync(string login, CancellationToken ct) => Task.FromResult(new CommitPerson("Eva Editor", $"42+{login}@users.noreply.github.com"));
	}

	private sealed class FakeGitHub : HttpMessageHandler
	{
		public string? PutBody { get; private set; }
		public int TokenRequests { get; private set; }
		public HttpStatusCode PutStatus { get; set; } = HttpStatusCode.OK;
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var url = request.RequestUri!.AbsolutePath;
			string json;
			if (url.EndsWith("/installation")) json = """{"id":7}""";
			else if (url.EndsWith("/access_tokens"))
			{
				TokenRequests++;
				json = $$"""{"token":"ghs_test","expires_at":"{{DateTimeOffset.UtcNow.AddHours(1):O}}"}""";
			}
			else if (url.StartsWith("/users/")) json = """{"id":42,"login":"Eva","name":null}""";
			else
			{
				PutBody = await request.Content!.ReadAsStringAsync(cancellationToken);
				if (PutStatus != HttpStatusCode.OK) return new(PutStatus);
				json = """{"content":{"sha":"new"}}""";
			}
			return new(HttpStatusCode.OK) { Content = new StringContent(json) };
		}
	}
}
