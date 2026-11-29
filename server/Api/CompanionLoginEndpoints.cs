using System.Net;
using GuildProfessions.Server.Data;
using GuildProfessions.Server.Modules.Annuaire.Contracts;
using GuildProfessions.Server.Services;
using GuildProfessions.Server.Shared;

namespace GuildProfessions.Server.Api;

/// <summary>« Se connecter avec Discord » depuis le compagnon (voir <see cref="CompanionLogin"/>).</summary>
public static class CompanionLoginEndpoints
{
	public sealed record PollRequest(string LoginId, string Secret);

	public static void MapCompanionLogin(this WebApplication app)
	{
		// 1. Le compagnon ouvre une connexion pour sa guilde.
		app.MapPost("/api/v1/companion/login", async (HttpRequest request, GuildDirectory guilds, CompanionLogin login, CancellationToken ct) =>
		{
			var guild = await guilds.FindByApiTokenAsync(request.Headers["X-Guild-Token"].ToString(), ct);
			if (guild is null)
			{
				return Results.Unauthorized();
			}
			if (!login.Available)
			{
				return Results.Json(new { error = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
			}
			var started = login.Begin(guild);
			return Results.Ok(new { loginId = started.LoginId, secret = started.Secret, loginUrl = started.LoginUrl, expiresIn = started.ExpiresIn });
		});

		// 2. Le navigateur du joueur : adresse courte, renvoyée vers Discord.
		app.MapGet("/connexion/{loginId}", (string loginId, CompanionLogin login) =>
			login.AuthorizeUrl(loginId) is { } url
				? Results.Redirect(url)
				: Page(null, false, "Lien expiré", "Ce lien de connexion a expiré. Reclique sur « Se connecter avec Discord » dans le menu du compagnon.",
					"Link expired", "This sign-in link has expired. Click \"Sign in with Discord\" again in the companion's menu."));

		// Retour de Discord : compte vérifié, token personnel attribué.
		app.MapGet("/api/v1/companion/login/callback", async (string? code, string? state, string? error, CompanionLogin login,
			GuildDirectory guilds, GuildContext guildContext, IServiceProvider services, ILoggerFactory loggers, CancellationToken ct) =>
		{
			if (state is null || !login.TryGetWaiting(state, out var pending))
			{
				return Page(null, false, "Lien expiré", "Cette connexion a expiré. Reclique sur « Se connecter avec Discord » dans le menu du compagnon.",
					"Link expired", "This sign-in has expired. Click \"Sign in with Discord\" again in the companion's menu.");
			}
			var guild = await guilds.FindByIdAsync(pending.GuildId, ct);
			if (guild is null)
			{
				login.Fail(pending, "guild");
				return Page(null, false, "Guilde introuvable", "Cette guilde n'existe plus sur Guildkeep.", "Guild not found", "This guild no longer exists on Guildkeep.");
			}
			if (error is not null || string.IsNullOrEmpty(code))
			{
				login.Fail(pending, "denied");
				return Page(guild, false, "Connexion annulée", "Tu n'as pas autorisé Guildkeep sur Discord. Tu peux recommencer depuis le menu du compagnon.",
					"Sign-in cancelled", "You didn't authorize Guildkeep on Discord. You can try again from the companion's menu.");
			}

			(string Id, string Name, HashSet<string> Servers) account;
			try
			{
				account = await login.DiscordAccountAsync(code, ct);
			}
			catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException)
			{
				loggers.CreateLogger("CompanionLogin").LogWarning(exception, "Connexion Discord du compagnon en échec pour « {Guild} ».", guild.Name);
				login.Fail(pending, "discord");
				return Page(guild, false, "Discord ne répond pas", "La connexion avec Discord a échoué. Réessaie dans un instant depuis le menu du compagnon.",
					"Discord didn't answer", "Signing in with Discord failed. Try again in a moment from the companion's menu.");
			}
			if (guild.DiscordServerId is { } serverId && !account.Servers.Contains(serverId))
			{
				login.Fail(pending, "not-member");
				return Page(guild, false, "Compte pas dans la guilde",
					$"Le compte Discord « {account.Name} » n'est pas membre du serveur Discord de {guild.Name}. Connecte-toi avec le compte que tu utilises sur ce serveur.",
					"Account not in the guild",
					$"The Discord account \"{account.Name}\" isn't a member of {guild.Name}'s Discord server. Sign in with the account you use on that server.");
			}

			guildContext.Use(guild);
			var uploadToken = await services.GetRequiredService<IAnnuaire>().UploadTokenForAsync(account.Id, account.Name, ct);
			login.Complete(pending, uploadToken, account.Name);
			return Page(guild, true, "Compagnon connecté",
				$"C'est fait, {account.Name} : ton compagnon est relié à ton compte Discord pour {guild.Name}. Tu peux fermer cette page.",
				"Companion connected",
				$"Done, {account.Name}: your companion is linked to your Discord account for {guild.Name}. You can close this page.");
		});

		// 3. Le compagnon attend la fin de la connexion.
		app.MapPost("/api/v1/companion/login/poll", (PollRequest body, CompanionLogin login) =>
			login.Check(body.LoginId, body.Secret) switch
			{
				null => Results.NotFound(),
				{ State: CompanionLogin.State.Waiting } => Results.Json(new { state = "waiting" }, statusCode: StatusCodes.Status202Accepted),
				{ State: CompanionLogin.State.Done } done => Results.Ok(new { state = "done", uploadToken = done.UploadToken, discordName = done.DiscordName }),
				var failed => Results.Ok(new { state = "failed", error = failed.Error }),
			});
	}

	// Page affichée dans le navigateur du joueur, dans la langue de la guilde.
	private static IResult Page(Guild? guild, bool success, string titleFr, string textFr, string titleEn, string textEn)
	{
		var english = BotLocalizer.FromLocale(guild?.Locale) == BotLanguage.English;
		var title = WebUtility.HtmlEncode(english ? titleEn : titleFr);
		var text = WebUtility.HtmlEncode(english ? textEn : textFr);
		var color = success ? "#3ba55d" : "#d4a72c";
		var html = $$"""
			<!doctype html>
			<html lang="{{(english ? "en" : "fr")}}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
			<title>Guildkeep — {{title}}</title>
			<style>body{font-family:system-ui,sans-serif;background:#15130f;color:#eee5d3;display:grid;place-items:center;min-height:100vh;margin:0}
			main{max-width:30rem;padding:2rem;border:1px solid #3a342a;border-radius:12px;background:#1d1a15}
			h1{font-size:1.3rem;color:{{color}};margin-top:0}p{line-height:1.5}</style></head>
			<body><main><h1>{{title}}</h1><p>{{text}}</p></main></body></html>
			""";
		return Results.Content(html, "text/html; charset=utf-8");
	}
}
