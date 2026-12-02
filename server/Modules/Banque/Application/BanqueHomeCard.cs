using GuildProfessions.Server.Shared;
using GuildProfessions.Server.Shared.Modules;

namespace GuildProfessions.Server.Modules.Banque.Application;

/// <summary>Carte du tableau de bord : l'or de la banque et son dernier relevé.</summary>
public sealed class BanqueHomeCard(GuildBankService bank, BotLocalizer l) : IHomeContributor
{
	public string Module => "Banque";

	public int Order => 60;

	public async Task<HomeCard?> BuildAsync(HomeViewer viewer, CancellationToken ct)
	{
		if (await bank.GetForAsync(new ExportViewer(DiscordId: viewer.DiscordId, SeesEverything: viewer.IsServerAdmin), ct) is not { } known)
		{
			return null;
		}
		var lines = new List<string>();
		if (known.Money is { } money)
		{
			lines.Add($"💰 {GuildBankService.FormatMoney(money, l)}");
		}
		var stacks = known.Tabs.Sum(t => t.Items.Count);
		lines.Add(l.T($"📦 {stacks} emplacement(s) occupé(s) dans {known.Tabs.Count} onglet(s)",
			$"📦 {stacks} occupied slot(s) in {known.Tabs.Count} tab(s)"));
		if (known.Tabs.Count > 0)
		{
			var latest = known.Tabs.MaxBy(t => t.At)!;
			lines.Add(l.T($"🕒 Relevée par {latest.By} <t:{latest.At}:R>", $"🕒 Recorded by {latest.By} <t:{latest.At}:R>"));
		}
		return new HomeCard(l.T("Banque de guilde", "Guild bank"), lines, l.T("/gkeep-guilde banque voir", "/gkeep-guild bank show"));
	}
}
