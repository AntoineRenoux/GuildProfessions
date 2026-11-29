using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GuildProfessions.Companion;

/// <summary>
/// « Se connecter avec Discord » : le compagnon ouvre une connexion pour la
/// guilde, ouvre le navigateur du joueur sur Discord, puis attend que le
/// serveur lui remette le token personnel, qu'il range lui-même dans la liste
/// des guildes du poste. Le joueur ne voit ni ne copie aucun token.
/// </summary>
public sealed class DiscordLogin(GuildStore guilds, string defaultApiBaseUrl, HttpClient? http = null)
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
	private readonly HttpClient _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

	public static TimeSpan PollEvery { get; set; } = TimeSpan.FromSeconds(2);

	public enum Outcome { Connected, Unavailable, Cancelled, NotMember, Expired, Failed }

	public sealed record Result(Outcome Outcome, string? DiscordName = null);

	private sealed record Started(string LoginId, string Secret, string LoginUrl, int ExpiresIn);

	private sealed record PollAnswer(string State, string? UploadToken, string? DiscordName, string? Error);

	public async Task<Result> RunAsync(GuildEntry guild, Action<string> openBrowser, CancellationToken ct)
	{
		var baseUri = new Uri((guild.ApiBaseUrl.Length > 0 ? guild.ApiBaseUrl : defaultApiBaseUrl).TrimEnd('/') + "/");
		using var begin = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "api/v1/companion/login"));
		begin.Headers.Add("X-Guild-Token", guild.Token);
		using var beginResponse = await _http.SendAsync(begin, ct);
		if (beginResponse.StatusCode == HttpStatusCode.ServiceUnavailable)
		{
			return new Result(Outcome.Unavailable);
		}
		beginResponse.EnsureSuccessStatusCode();
		var started = await beginResponse.Content.ReadFromJsonAsync<Started>(JsonOptions, ct)
			?? throw new InvalidOperationException("Réponse de connexion vide.");

		openBrowser(started.LoginUrl);

		var deadline = DateTime.UtcNow.AddSeconds(started.ExpiresIn);
		while (DateTime.UtcNow < deadline)
		{
			await Task.Delay(PollEvery, ct);
			using var poll = await _http.PostAsJsonAsync(new Uri(baseUri, "api/v1/companion/login/poll"),
				new { loginId = started.LoginId, secret = started.Secret }, JsonOptions, ct);
			if (poll.StatusCode == HttpStatusCode.NotFound)
			{
				return new Result(Outcome.Expired);
			}
			if (poll.StatusCode == HttpStatusCode.Accepted)
			{
				continue;
			}
			poll.EnsureSuccessStatusCode();
			var answer = await poll.Content.ReadFromJsonAsync<PollAnswer>(JsonOptions, ct);
			if (answer?.State == "done" && answer.UploadToken is { Length: > 0 } token)
			{
				guilds.SetUploadToken(guild.Token, token, answer.DiscordName ?? "");
				return new Result(Outcome.Connected, answer.DiscordName);
			}
			return new Result(answer?.Error switch
			{
				"denied" => Outcome.Cancelled,
				"not-member" => Outcome.NotMember,
				"expired" => Outcome.Expired,
				_ => Outcome.Failed,
			});
		}
		return new Result(Outcome.Expired);
	}

	/// <summary>Phrase du journal pour l'issue d'une connexion.</summary>
	public static string Describe(Result result, string guildName) => result.Outcome switch
	{
		Outcome.Connected => $"Connecté à Discord en tant que {result.DiscordName} pour « {guildName} » : tes actions d'officier en jeu sont reconnues.",
		Outcome.Unavailable => "La connexion avec Discord n'est pas encore disponible sur ce serveur Guildkeep.",
		Outcome.Cancelled => "Connexion Discord annulée.",
		Outcome.NotMember => $"Ce compte Discord n'est pas membre du serveur Discord de « {guildName} » : reconnecte-toi avec le bon compte.",
		Outcome.Expired => "Connexion Discord expirée (10 minutes) : reclique sur « Se connecter avec Discord ».",
		_ => "Connexion Discord en échec : réessaie dans un instant.",
	};

	/// <summary>Ouvre une adresse dans le navigateur par défaut ; en cas d'échec, l'adresse est écrite dans le journal.</summary>
	public static void OpenInBrowser(string url)
	{
		try
		{
			if (OperatingSystem.IsMacOS())
			{
				Process.Start("open", [url]);
			}
			else if (OperatingSystem.IsLinux())
			{
				Process.Start("xdg-open", [url]);
			}
			else
			{
				Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
			}
			SyncService.Log("Navigateur ouvert sur Discord : autorise Guildkeep pour relier ce compagnon à ton compte.");
		}
		catch (Exception exception)
		{
			SyncService.Log($"Navigateur impossible à ouvrir ({exception.Message}). Ouvre cette adresse : {url}");
		}
	}
}
