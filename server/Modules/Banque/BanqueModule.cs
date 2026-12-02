using GuildProfessions.Server.Modules.Banque.Application;
using GuildProfessions.Server.Shared.Modules;

namespace GuildProfessions.Server.Modules.Banque;

/// <summary>Module Banque : contenu de la banque de guilde, relevé par les membres qui l'ouvrent en jeu.</summary>
public static class BanqueModule
{
	public static IServiceCollection AddBanqueModule(this IServiceCollection services)
	{
		services.AddScoped<GuildBankService>();
		services.AddUploadContributor<BanqueUploadContributor>();
		services.AddExportContributor<BanqueExportContributor>();
		services.AddHomeContributor<BanqueHomeCard>();
		return services;
	}
}
