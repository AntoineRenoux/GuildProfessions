using System.Net;
using System.Text;
using GuildProfessions.Server.Data;
using GuildProfessions.Server.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GuildProfessions.Server.Tests;

/// <summary>« Se connecter avec Discord » depuis le compagnon : le token n'est remis qu'au compagnon qui a ouvert la connexion.</summary>
public sealed class CompanionLoginTests
{
	private static readonly Guild Guild = new() { Id = 7, Name = "FORMER HOPE", Slug = "former-hope", ApiToken = "g", InviteCode = "c" };

	private static CompanionLogin Login(bool configured = true, HttpMessageHandler? discord = null) => new(
		new ConfigurationBuilder().AddInMemoryCollection(configured
			? new Dictionary<string, string?> { ["Discord:ApplicationId"] = "123", ["Discord:ClientSecret"] = "s", ["Api:PublicUrl"] = "https://gk.test/" }
			: new Dictionary<string, string?>()).Build(),
		new Factory(discord ?? new FakeDiscord()),
		NullLogger<CompanionLogin>.Instance);

	[Fact]
	public void Token_Should_OnlyGoToTheCompanionHoldingTheSecret_AndOnlyOnce()
	{
		var login = Login();
		var started = login.Begin(Guild);
		Assert.StartsWith("https://gk.test/connexion/", started.LoginUrl);
		Assert.Equal(CompanionLogin.State.Waiting, login.Check(started.LoginId, started.Secret)!.State);
		Assert.Null(login.Check(started.LoginId, "pas-le-bon-secret"));

		Assert.True(login.TryGetWaiting(started.LoginId, out var pending));
		login.Complete(pending, "token-perso", "Nayra");

		var done = login.Check(started.LoginId, started.Secret)!;
		Assert.Equal(("token-perso", "Nayra"), (done.UploadToken, done.DiscordName));
		Assert.Null(login.Check(started.LoginId, started.Secret)); // remis une seule fois
	}

	[Fact]
	public void AuthorizeUrl_Should_PointToDiscord_WithTheRegisteredRedirect()
	{
		var login = Login();
		var url = login.AuthorizeUrl(login.Begin(Guild).LoginId)!;
		Assert.StartsWith("https://discord.com/oauth2/authorize?", url);
		Assert.Contains(Uri.EscapeDataString("https://gk.test/api/v1/companion/login/callback"), url);
		Assert.Contains(Uri.EscapeDataString("identify guilds"), url);
		Assert.Null(login.AuthorizeUrl("inconnu"));
		Assert.False(Login(configured: false).Available);
	}

	[Fact]
	public async Task DiscordAccount_Should_ReturnTheUserAndTheirServers()
	{
		var account = await Login().DiscordAccountAsync("code", CancellationToken.None);
		Assert.Equal(("42", "Nayra"), (account.Id, account.Name));
		Assert.Contains("900", account.Servers);
	}

	private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
	{
		public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
	}

	private sealed class FakeDiscord : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var path = request.RequestUri!.AbsolutePath;
			var json = path switch
			{
				"/api/v10/oauth2/token" => """{"access_token":"a","token_type":"Bearer"}""",
				"/api/v10/users/@me" => """{"id":"42","username":"nayra","global_name":"Nayra"}""",
				"/api/v10/users/@me/guilds" => """[{"id":"900"},{"id":"901"}]""",
				_ => null,
			};
			return Task.FromResult(json is null
				? new HttpResponseMessage(HttpStatusCode.NotFound)
				: new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
		}
	}
}
