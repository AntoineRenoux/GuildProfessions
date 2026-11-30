using System.Net;
using System.Text.Json;
using GuildProfessions.Companion;
using Xunit;

namespace GuildProfessions.Companion.Tests;

/// <summary>« Signaler un bug » : journaux joints (7 derniers jours s'ils sont longs), tickets de l'addon lus et envoyés.</summary>
public sealed class BugReportTests
{
	private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0);

	[Fact]
	public void ShortLog_Should_BeSentWhole()
	{
		var log = "2026-10-01 [10:00:00] très ancien\n2026-11-30 [11:00:00] récent";
		Assert.Equal(log, BugReports.LastDaysIfLong(log, Now));
	}

	[Fact]
	public void LongLog_Should_KeepOnlyTheLastSevenDays_WithTheirContinuationLines()
	{
		var log = string.Join('\n',
			"2026-11-20 [10:00:00] trop vieux",
			"   suite de la vieille erreur",
			"2026-11-23 [08:00:00] il y a 7 jours",
			"2026-11-29 [22:00:00] Up-sync en échec : System.Exception",
			"   at GuildProfessions.Companion.SyncService",
			"2026-11-30 [11:59:00] dernière ligne");

		var kept = BugReports.LastDaysIfLong(log, Now, longChars: 10);

		Assert.DoesNotContain("trop vieux", kept);
		Assert.DoesNotContain("vieille erreur", kept);
		Assert.Contains("il y a 7 jours", kept);
		Assert.Contains("   at GuildProfessions.Companion.SyncService", kept);
		Assert.EndsWith("dernière ligne\n", kept);
	}

	[Fact]
	public void AddonReports_Should_BeRead_WithTheAddonLog()
	{
		const string saved = """
			GuildkeepDB = {
				["bugReports"] = {
					{ ["id"] = "Nayra-1700000000-1", ["text"] = "La liste des commandes reste vide", ["at"] = 1700000000,
						["character"] = "Nayra Ombrelune", ["guild"] = "FORMER HOPE", ["version"] = "1.0.120",
						["log"] = { "2026-11-30 10:00:00 Import appliqué", "2026-11-30 10:01:00 Erreur" } },
					{ ["id"] = "vide", ["text"] = "   " },
				},
			}
			""";

		var report = Assert.Single(BugReports.ReadAddonReports(saved));
		Assert.Equal(("Nayra-1700000000-1", "Nayra Ombrelune", "FORMER HOPE", "1.0.120"),
			(report.Id, report.Character, report.Guild, report.AddonVersion));
		Assert.Equal(2, report.Log.Count);
		Assert.Empty(BugReports.ReadAddonReports("GuildkeepDB = { }"));
	}

	[Fact]
	public void Report_Should_GoToTheGuildItNames_OrTheFirstOne()
	{
		var guilds = new List<GuildEntry> { new() { Name = "Les Autres", Token = "b" }, new() { Name = "FORMER HOPE", Token = "a" } };
		Assert.Equal("a", BugReports.GuildFor(guilds, "former hope")!.Token);
		Assert.Equal("b", BugReports.GuildFor(guilds, "Inconnue")!.Token);
		Assert.Null(BugReports.GuildFor([], "FORMER HOPE"));
	}

	[Fact]
	public void ComposedLog_Should_PutTheAddonLogFirst()
	{
		var log = BugReports.ComposeLog(["2026-11-30 10:00:00 Import appliqué"], Now);
		Assert.True(log.IndexOf("Journal de l'addon", StringComparison.Ordinal) < log.IndexOf("Journal du compagnon", StringComparison.Ordinal));
		Assert.Contains("Import appliqué", log);
	}

	[Fact]
	public async Task Send_Should_UseThePersonalToken_AndPostTheReport()
	{
		var server = new FakeServer(HttpStatusCode.OK);
		using var http = new HttpClient(server);
		var guild = new GuildEntry { Name = "FORMER HOPE", Token = "guilde", UploadToken = "perso" };
		var payload = new BugReportPayload("id", "Ça plante", "companion", "Nayra", null, null, "1.0.120", "macOS", "journal");

		var result = await BugReports.SendAsync(http, new Uri("https://gk.test/"), guild, payload, CancellationToken.None);

		Assert.Equal(BugReportResult.Sent, result);
		Assert.Equal("https://gk.test/api/v1/bug-report", server.Uri!.ToString());
		Assert.Equal("perso", server.UploadToken);
		using var body = JsonDocument.Parse(server.Body!);
		Assert.Equal("Ça plante", body.RootElement.GetProperty("description").GetString());
		Assert.Equal("journal", body.RootElement.GetProperty("log").GetString());
	}

	[Theory]
	[InlineData(HttpStatusCode.TooManyRequests, BugReportResult.TooMany)]
	[InlineData(HttpStatusCode.Unauthorized, BugReportResult.Unauthorized)]
	[InlineData(HttpStatusCode.InternalServerError, BugReportResult.Failed)]
	public async Task Send_Should_ReportWhatWentWrong(HttpStatusCode status, BugReportResult expected)
	{
		using var http = new HttpClient(new FakeServer(status));
		var payload = new BugReportPayload("id", "Bug", "companion", null, null, null, null, null, null);
		Assert.Equal(expected, await BugReports.SendAsync(http, new Uri("https://gk.test/"),
			new GuildEntry { Token = "g" }, payload, CancellationToken.None));
	}

	private sealed class FakeServer(HttpStatusCode status) : HttpMessageHandler
	{
		public Uri? Uri { get; private set; }
		public string? UploadToken { get; private set; }
		public string? Body { get; private set; }

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
		{
			Uri = request.RequestUri;
			UploadToken = request.Headers.TryGetValues("X-Upload-Token", out var values) ? values.Single() : null;
			Body = await request.Content!.ReadAsStringAsync(ct);
			return new HttpResponseMessage(status);
		}
	}
}
