using Discord;
using Discord.Rest;
using GuildProfessions.Server.Discord;
using GuildProfessions.Server.Services;

namespace GuildProfessions.Server.Hosting;

/// <summary>
/// Discord vu de l'API : un client REST, sans gateway. Les messages privés et
/// annonces déclenchés par un envoi du compagnon, un ticket ou le site partent
/// directement, que le processus du bot tourne ou non.
/// </summary>
public static class ApiDiscord
{
	public static IServiceCollection AddGuildkeepApiDiscord(this IServiceCollection services)
	{
		services.AddSingleton(new DiscordRestClient(new DiscordRestConfig { LogLevel = LogSeverity.Info }));
		services.AddSingleton<IDiscordClient>(provider => provider.GetRequiredService<DiscordRestClient>());
		services.AddSingleton<IBugReportNotifier, BugReportNotifier>();
		services.AddHostedService<DiscordRestLogin>();
		return services;
	}
}

/// <summary>
/// Authentifie le client REST de l'API. Sans token, ou si Discord refuse
/// (panne, token révoqué), l'API tourne quand même et réessaie chaque minute :
/// les notifications reprennent dès que la connexion passe.
/// </summary>
public sealed class DiscordRestLogin(DiscordRestClient client, IConfiguration config, ILogger<DiscordRestLogin> logger)
	: BackgroundService
{
	private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		var token = config["Discord:Token"];
		if (string.IsNullOrEmpty(token))
		{
			logger.LogWarning("Discord:Token absent — l'API n'enverra aucun message Discord.");
			return;
		}
		while (!stoppingToken.IsCancellationRequested)
		{
			try
			{
				await client.LoginAsync(TokenType.Bot, token);
				logger.LogInformation("Client REST Discord de l'API connecté ({Bot}).", client.CurrentUser?.Username);
				return;
			}
			catch (global::Discord.Net.HttpException exception) when (exception.HttpCode == System.Net.HttpStatusCode.Unauthorized)
			{
				// Token refusé : réessayer n'y changera rien avant un nouveau token (et un redémarrage).
				logger.LogError(exception, "Token Discord refusé : l'API n'enverra aucun message Discord.");
				return;
			}
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				logger.LogError(exception, "Connexion REST à Discord impossible : nouvel essai dans une minute.");
			}
			try
			{
				await Task.Delay(RetryDelay, stoppingToken);
			}
			catch (OperationCanceledException)
			{
				return;
			}
		}
	}

	public override async Task StopAsync(CancellationToken cancellationToken)
	{
		await base.StopAsync(cancellationToken);
		if (client.LoginState == LoginState.LoggedIn)
		{
			await client.LogoutAsync();
		}
	}
}
