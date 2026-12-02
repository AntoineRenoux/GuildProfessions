using Discord;
using Discord.Rest;
using Discord.WebSocket;

namespace GuildProfessions.Server.Shared;

/// <summary>
/// Le client Discord peut-il envoyer maintenant ? Le bot passe par la gateway
/// (client socket, qui doit être connecté) ; l'API n'a qu'un client REST, qui
/// suffit dès qu'il est authentifié. Hors de ces cas, on n'envoie rien : une
/// notification ne fait jamais échouer l'écriture qui la déclenche.
/// </summary>
public static class DiscordReady
{
	public static bool Is(IDiscordClient client) => client switch
	{
		DiscordSocketClient socket => socket.LoginState == LoginState.LoggedIn && socket.ConnectionState == ConnectionState.Connected,
		BaseDiscordClient rest => rest.LoginState == LoginState.LoggedIn,
		_ => client.ConnectionState == ConnectionState.Connected,
	};
}
