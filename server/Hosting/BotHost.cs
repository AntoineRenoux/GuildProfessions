using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using GuildProfessions.Server.Data;
using GuildProfessions.Server.Discord;
using GuildProfessions.Server.Services;
using Microsoft.EntityFrameworkCore;

namespace GuildProfessions.Server.Hosting;

/// <summary>
/// Processus du bot Discord (« dotnet GuildProfessions.Server.dll bot ») :
/// mêmes modules et même base que l'API, mais ni Kestrel ni site. Un crash
/// ou une charge du bot ne touche plus le site et l'API, et inversement.
/// </summary>
public static class BotHost
{
	public const string Argument = "bot";

	public static async Task RunAsync(string[] args)
	{
		var builder = Host.CreateApplicationBuilder(args);
		builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
		builder.Services.AddDbContext<AppDbContext>(options =>
			options.UseSqlite(builder.Configuration.GetConnectionString("Default")));
		builder.Services.AddGuildkeep();
		builder.Services.AddGuildkeepBot();

		var host = builder.Build();
		// L'API est seule à migrer la base : le bot attend un schéma à jour
		// plutôt que de lire des tables qui n'existent pas encore.
		await WaitForSchemaAsync(host.Services, host.Services.GetRequiredService<ILogger<AppDbContext>>());
		await host.RunAsync();
	}

	/// <summary>Services propres au bot : client gateway, commandes, pseudos, notifications.</summary>
	public static IServiceCollection AddGuildkeepBot(this IServiceCollection services)
	{
		services.AddSingleton(new DiscordSocketClient(new DiscordSocketConfig
		{
			GatewayIntents = GatewayIntents.Guilds,
			LogLevel = LogSeverity.Debug,
		}));
		services.AddSingleton<IDiscordClient>(provider => provider.GetRequiredService<DiscordSocketClient>());
		services.AddSingleton(provider =>
			new InteractionService(provider.GetRequiredService<DiscordSocketClient>(), BotInteractionConfig.Create()));
		services.AddSingleton<NicknameSync>();
		services.AddSingleton<IBugReportNotifier, BugReportNotifier>();
		services.AddHostedService<DiscordBotService>();
		return services;
	}

	private static async Task WaitForSchemaAsync(IServiceProvider services, ILogger logger)
	{
		var warned = false;
		while (true)
		{
			try
			{
				await using var scope = services.CreateAsyncScope();
				var pending = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.GetPendingMigrationsAsync();
				if (!pending.Any())
				{
					return;
				}
				if (!warned)
				{
					logger.LogWarning("Base pas encore migrée ({Count} migration(s) en attente) : le bot attend l'API.", pending.Count());
					warned = true;
				}
			}
			catch (Exception exception)
			{
				if (!warned)
				{
					logger.LogWarning(exception, "Base illisible pour l'instant : le bot attend l'API.");
					warned = true;
				}
			}
			await Task.Delay(TimeSpan.FromSeconds(5));
		}
	}
}
