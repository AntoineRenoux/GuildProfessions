using Discord;
using Discord.Interactions;
using Discord.Rest;
using Discord.WebSocket;
using GuildProfessions.Server.Data;
using GuildProfessions.Server.Discord;
using GuildProfessions.Server.Hosting;
using GuildProfessions.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetArchTest.Rules;
using Xunit;

namespace GuildProfessions.Server.Tests;

/// <summary>
/// Le bot et l'API tournent dans deux processus (deux conteneurs) : l'API ne
/// doit jamais embarquer la gateway Discord ni les commandes, et chaque hôte
/// doit pouvoir construire tout ce que ses modules demandent.
/// </summary>
public sealed class HostingTests
{
	private static ServiceProvider Build(Action<IServiceCollection> host)
	{
		var services = new ServiceCollection()
			.AddLogging()
			.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
			.AddDbContext<AppDbContext>(options => options.UseSqlite("Data Source=:memory:"))
			.AddGuildkeep();
		host(services);
		return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
	}

	private static IEnumerable<Type> HostedServiceTypes(IServiceCollection services) =>
		services.Where(d => d.ServiceType == typeof(IHostedService)).Select(d => d.ImplementationType!);

	[Fact]
	public void Api_Should_NotHostTheDiscordGateway()
	{
		var services = new ServiceCollection().AddGuildkeep().AddGuildkeepApiDiscord();

		Assert.DoesNotContain(services, d => d.ServiceType == typeof(DiscordSocketClient));
		Assert.DoesNotContain(services, d => d.ServiceType == typeof(InteractionService));
		Assert.DoesNotContain(typeof(DiscordBotService), HostedServiceTypes(services));
	}

	[Fact]
	public void Api_Should_SendNotificationsThroughRest()
	{
		using var provider = Build(services => services.AddGuildkeepApiDiscord());

		Assert.IsType<DiscordRestClient>(provider.GetRequiredService<IDiscordClient>());
		Assert.IsType<BugReportNotifier>(provider.GetRequiredService<IBugReportNotifier>());
		Assert.NotNull(provider.GetRequiredService<ICraftOrderNotifier>());
		Assert.NotNull(provider.GetRequiredService<IAnnouncementPublisher>());
	}

	[Fact]
	public void Bot_Should_HostTheGatewayAndItsNotifiers()
	{
		var collection = new ServiceCollection();
		collection.AddGuildkeepBot();
		Assert.Contains(typeof(DiscordBotService), HostedServiceTypes(collection));

		using var provider = Build(services => services.AddGuildkeepBot());
		Assert.IsType<DiscordSocketClient>(provider.GetRequiredService<IDiscordClient>());
		Assert.Same(provider.GetRequiredService<DiscordSocketClient>(), provider.GetRequiredService<IDiscordClient>());
		Assert.NotNull(provider.GetRequiredService<InteractionService>());
		Assert.NotNull(provider.GetRequiredService<NicknameSync>());
		Assert.NotNull(provider.GetRequiredService<ICraftOrderNotifier>());
		Assert.NotNull(provider.GetRequiredService<IAnnouncementPublisher>());
		Assert.NotNull(provider.GetRequiredService<IBugReportNotifier>());
	}

	[Fact]
	public async Task Bot_Should_LoadEveryInteractionModule()
	{
		using var provider = Build(services => services.AddGuildkeepBot());
		using var scope = provider.CreateScope();
		var interactions = provider.GetRequiredService<InteractionService>();

		foreach (var type in DiscordBotService.InteractionModuleTypes())
		{
			await interactions.AddModuleAsync(type, scope.ServiceProvider);
		}

		Assert.NotEmpty(interactions.Modules);
	}

	[Fact]
	public void Api_Should_NotDependOnTheDiscordGateway()
	{
		var result = Types.InAssembly(typeof(BotHost).Assembly)
			.That().ResideInNamespace("GuildProfessions.Server.Api")
			.ShouldNot().HaveDependencyOnAny("Discord.WebSocket", "Discord.Interactions", "GuildProfessions.Server.Discord")
			.GetResult();

		Assert.True(result.IsSuccessful,
			"L'API dépend de la gateway Discord : " + string.Join(", ", result.FailingTypeNames ?? []));
	}
}
