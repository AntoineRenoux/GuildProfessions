using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using GuildProfessions.Server.Data;

namespace GuildProfessions.Server.Services;

/// <summary>
/// « Se connecter avec Discord » depuis le compagnon : le joueur clique, son
/// navigateur s'ouvre sur Discord, il autorise, et le compagnon reçoit tout
/// seul son token personnel. Aucun token à copier.
///
/// 1. Le compagnon ouvre une connexion (token de guilde) : il reçoit l'adresse à
///    ouvrir et un secret d'attente, qu'il est seul à connaître.
/// 2. Le navigateur passe par Discord (OAuth2, portées identify + guilds) puis
///    revient sur le rappel : le serveur vérifie que le compte est bien membre
///    du serveur Discord de la guilde, puis lui attribue son token personnel.
/// 3. Le compagnon, qui interroge avec son secret, récupère le token.
///
/// Les connexions en cours vivent en mémoire (un seul processus serveur) et
/// expirent au bout de 10 minutes : un redémarrage demande juste de recliquer.
/// </summary>
public sealed class CompanionLogin(IConfiguration config, IHttpClientFactory httpFactory, ILogger<CompanionLogin> logger)
{
	public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
	private const int MaxPending = 2000;
	private const string DiscordApi = "https://discord.com/api/v10";

	private static readonly ConcurrentDictionary<string, PendingLogin> Pending = new();

	public enum State { Waiting, Done, Failed }

	public sealed class PendingLogin
	{
		public required string Id { get; init; }
		public required byte[] SecretHash { get; init; }
		public required int GuildId { get; init; }
		public required DateTime CreatedUtc { get; init; }
		public State State { get; set; } = State.Waiting;
		public string? UploadToken { get; set; }
		public string? DiscordName { get; set; }
		public string? Error { get; set; }
	}

	public sealed record Started(string LoginId, string Secret, string LoginUrl, int ExpiresIn);

	public sealed record Poll(State State, string? UploadToken, string? DiscordName, string? Error);

	private string? ClientId => config["Discord:ApplicationId"] is { Length: > 0 } id ? id : null;

	private string? ClientSecret => config["Discord:ClientSecret"] is { Length: > 0 } secret ? secret : null;

	/// <summary>La connexion Discord est-elle réglée sur ce serveur (identifiant et secret OAuth) ?</summary>
	public bool Available => ClientId is not null && ClientSecret is not null;

	/// <summary>Adresse de retour, à déclarer dans le portail Discord (OAuth2 → Redirects).</summary>
	public string RedirectUri => $"{GuildPackBuilder.PublicApiUrl(config)}/api/v1/companion/login/callback";

	public Started Begin(Guild guild)
	{
		Purge();
		if (Pending.Count >= MaxPending)
		{
			throw new InvalidOperationException("Trop de connexions en cours.");
		}
		var id = NewSecret(24);
		var secret = NewSecret(32);
		Pending[id] = new PendingLogin
		{
			Id = id,
			SecretHash = SHA256.HashData(Encoding.UTF8.GetBytes(secret)),
			GuildId = guild.Id,
			CreatedUtc = DateTime.UtcNow,
		};
		return new Started(id, secret, $"{GuildPackBuilder.PublicApiUrl(config)}/connexion/{id}", (int)Lifetime.TotalSeconds);
	}

	/// <summary>Adresse d'autorisation Discord d'une connexion en cours (null : inconnue ou expirée).</summary>
	public string? AuthorizeUrl(string loginId)
	{
		if (!Available || !TryGetWaiting(loginId, out _))
		{
			return null;
		}
		return "https://discord.com/oauth2/authorize?response_type=code" +
			$"&client_id={Uri.EscapeDataString(ClientId!)}" +
			$"&scope={Uri.EscapeDataString("identify guilds")}" +
			$"&redirect_uri={Uri.EscapeDataString(RedirectUri)}" +
			$"&state={Uri.EscapeDataString(loginId)}&prompt=none";
	}

	/// <summary>Connexion en attente de Discord (pour le rappel).</summary>
	public bool TryGetWaiting(string loginId, out PendingLogin login)
	{
		if (Pending.TryGetValue(loginId, out var found) && found.State == State.Waiting && !Expired(found))
		{
			login = found;
			return true;
		}
		login = null!;
		return false;
	}

	/// <summary>Compte Discord de l'autorisation (id, nom) et serveurs Discord dont il est membre.</summary>
	public async Task<(string Id, string Name, HashSet<string> Servers)> DiscordAccountAsync(string code, CancellationToken ct)
	{
		var http = httpFactory.CreateClient();
		using var exchange = await http.PostAsync($"{DiscordApi}/oauth2/token", new FormUrlEncodedContent(new Dictionary<string, string>
		{
			["grant_type"] = "authorization_code",
			["code"] = code,
			["redirect_uri"] = RedirectUri,
			["client_id"] = ClientId!,
			["client_secret"] = ClientSecret!,
		}), ct);
		exchange.EnsureSuccessStatusCode();
		var token = await exchange.Content.ReadFromJsonAsync<TokenResponse>(ct)
			?? throw new InvalidOperationException("Réponse OAuth vide.");

		var user = await GetAsync<DiscordUser>(http, "users/@me", token.AccessToken, ct);
		var servers = await GetAsync<List<DiscordServer>>(http, "users/@me/guilds", token.AccessToken, ct);
		return (user.Id, user.GlobalName ?? user.Username, servers.Select(s => s.Id).ToHashSet());
	}

	public void Complete(PendingLogin login, string uploadToken, string discordName)
	{
		login.UploadToken = uploadToken;
		login.DiscordName = discordName;
		login.State = State.Done;
	}

	public void Fail(PendingLogin login, string error)
	{
		login.Error = error;
		login.State = State.Failed;
	}

	/// <summary>Le compagnon demande où en est sa connexion ; le token n'est remis qu'une fois, à qui connaît le secret.</summary>
	public Poll? Check(string loginId, string secret)
	{
		if (!Pending.TryGetValue(loginId, out var login) ||
			!CryptographicOperations.FixedTimeEquals(login.SecretHash, SHA256.HashData(Encoding.UTF8.GetBytes(secret ?? ""))))
		{
			return null;
		}
		if (Expired(login))
		{
			Pending.TryRemove(loginId, out _);
			return new Poll(State.Failed, null, null, "expired");
		}
		if (login.State != State.Waiting)
		{
			Pending.TryRemove(loginId, out _);
		}
		return new Poll(login.State, login.UploadToken, login.DiscordName, login.Error);
	}

	private static bool Expired(PendingLogin login) => DateTime.UtcNow - login.CreatedUtc > Lifetime;

	private static void Purge()
	{
		foreach (var (id, login) in Pending)
		{
			if (Expired(login))
			{
				Pending.TryRemove(id, out _);
			}
		}
	}

	private static string NewSecret(int bytes) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));

	private async Task<T> GetAsync<T>(HttpClient http, string path, string accessToken, CancellationToken ct)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, $"{DiscordApi}/{path}");
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
		using var response = await http.SendAsync(request, ct);
		if (!response.IsSuccessStatusCode)
		{
			logger.LogWarning("Discord a refusé {Path} : {Status}.", path, (int)response.StatusCode);
		}
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new InvalidOperationException($"Réponse Discord vide ({path}).");
	}

	private sealed record TokenResponse([property: JsonPropertyName("access_token")] string AccessToken);

	private sealed record DiscordUser(
		[property: JsonPropertyName("id")] string Id,
		[property: JsonPropertyName("username")] string Username,
		[property: JsonPropertyName("global_name")] string? GlobalName);

	private sealed record DiscordServer([property: JsonPropertyName("id")] string Id);
}
