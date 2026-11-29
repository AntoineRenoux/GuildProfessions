using System.Net;
using System.Text;
using GuildProfessions.Companion;
using Xunit;

namespace GuildProfessions.Companion.Tests;

/// <summary>« Se connecter avec Discord » : le navigateur s'ouvre, le token reçu est rangé sans que le joueur le voie.</summary>
public sealed class DiscordLoginTests : IDisposable
{
	private readonly string _directory = Path.Combine(Path.GetTempPath(), "gk-login-" + Guid.NewGuid().ToString("N"));

	public void Dispose()
	{
		if (Directory.Exists(_directory))
		{
			Directory.Delete(_directory, recursive: true);
		}
	}

	[Fact]
	public async Task Login_Should_OpenTheBrowser_ThenStoreThePersonalToken()
	{
		DiscordLogin.PollEvery = TimeSpan.FromMilliseconds(1);
		var store = new GuildStore(Path.Combine(_directory, "guildes.json"));
		var guild = new GuildEntry { Name = "FORMER HOPE", Token = "pack", ApiBaseUrl = "https://gk.test" };
		store.AddOrUpdate(guild);
		var server = new FakeServer();
		string? opened = null;

		var result = await new DiscordLogin(store, "https://gk.test", new HttpClient(server)).RunAsync(guild, url => opened = url, CancellationToken.None);

		Assert.Equal(DiscordLogin.Outcome.Connected, result.Outcome);
		Assert.Equal("https://gk.test/connexion/l1", opened);
		Assert.Equal("pack", server.GuildTokenSeen);
		var saved = Assert.Single(store.Load());
		Assert.Equal(("perso", "Nayra"), (saved.UploadToken, saved.DiscordName));
	}

	[Fact]
	public async Task Login_Should_SayWhenTheServerHasNoDiscordSignIn()
	{
		var store = new GuildStore(Path.Combine(_directory, "guildes.json"));
		var guild = new GuildEntry { Name = "FORMER HOPE", Token = "pack", ApiBaseUrl = "https://gk.test" };
		var result = await new DiscordLogin(store, "https://gk.test", new HttpClient(new FakeServer { Unavailable = true }))
			.RunAsync(guild, _ => Assert.Fail("pas de navigateur"), CancellationToken.None);
		Assert.Equal(DiscordLogin.Outcome.Unavailable, result.Outcome);
	}

	private sealed class FakeServer : HttpMessageHandler
	{
		private int _polls;
		public bool Unavailable { get; init; }
		public string? GuildTokenSeen { get; private set; }

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			HttpResponseMessage Json(HttpStatusCode code, string json) =>
				new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
			var response = request.RequestUri!.AbsolutePath switch
			{
				"/api/v1/companion/login" when Unavailable => Json(HttpStatusCode.ServiceUnavailable, """{"error":"unavailable"}"""),
				"/api/v1/companion/login" => Begin(request),
				"/api/v1/companion/login/poll" => ++_polls < 3
					? Json(HttpStatusCode.Accepted, """{"state":"waiting"}""")
					: Json(HttpStatusCode.OK, """{"state":"done","uploadToken":"perso","discordName":"Nayra"}"""),
				_ => new HttpResponseMessage(HttpStatusCode.NotFound),
			};
			return Task.FromResult(response);

			HttpResponseMessage Begin(HttpRequestMessage begin)
			{
				GuildTokenSeen = begin.Headers.GetValues("X-Guild-Token").Single();
				return Json(HttpStatusCode.OK, """{"loginId":"l1","secret":"s","loginUrl":"https://gk.test/connexion/l1","expiresIn":600}""");
			}
		}
	}
}
