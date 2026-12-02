using Discord;
using Discord.Interactions;
using GuildProfessions.Server.Modules.Banque.Application;
using GuildProfessions.Server.Modules.Banque.Presentation;
using GuildProfessions.Server.Shared;
using GuildProfessions.Server.Shared.Modules;

namespace GuildProfessions.Server.Discord;

// Commandes Discord du module Banque : /gkeep-guild bank (contenu de la banque de guilde).
// Le groupe reste imbriqué dans GkeepGuildModule (Discord ne connaît les sous-commandes que
// par imbrication) et ne dépend que de son module. Le relevé, lui, se fait forcément en jeu :
// il faut ouvrir la banque auprès d'un banquier.
public sealed partial class GkeepGuildModule
{
	// ---- Banque de guilde -----------------------------------------------------------------------

	[Group("bank", "Guild bank content, as last seen in game")]
	[RequireRegisteredGuild]
	public sealed class BankGroup(GuildBankService bank, BotLocalizer l) : GuildkeepGroup
	{
		private string NeverRecorded() => l.T(
			"Personne n'a encore relevé la banque de guilde. Il suffit qu'un membre avec l'addon ouvre la banque en jeu : son contenu arrive ici après son prochain /reload.",
			"Nobody has recorded the guild bank yet. A member with the addon just needs to open the bank in game: its content shows up here after their next /reload.");

		private static string Seen(long at) => $"<t:{at}:R>";

		// Onglets visibles selon le rang en jeu des personnages liés ; un administrateur du serveur voit tout.
		private Task<GuildBankService.BankViewer> ViewerAsync() =>
			bank.ViewerAsync(new ExportViewer(DiscordId: DiscordId, SeesEverything: IsServerAdmin));

		private string Line(GuildBankService.BankItem item) => $"**{item.Name}** ×{item.Total}";

		[SlashCommand("show", "Guild bank: gold and tabs, or the content of one tab")]
		public async Task ShowAsync(
			[Summary("tab", "A tab (default: summary of every tab)"), Autocomplete(typeof(BankTabAutocompleteHandler))] int? tab = null)
		{
			await DeferAsync(ephemeral: true);
			if (await bank.GetForAsync(await ViewerAsync()) is not { } known)
			{
				await FollowupAsync(NeverRecorded(), ephemeral: true);
				return;
			}
			if (tab is { } index)
			{
				var chosen = known.Tabs.FirstOrDefault(t => t.Index == index);
				if (chosen is null)
				{
					await FollowupAsync(l.T("Cet onglet n'a pas encore été relevé, ou ton rang ne permet pas de le voir.",
						"This tab has not been recorded yet, or your rank can't see it."), ephemeral: true);
					return;
				}
				var items = GuildBankService.Totals([chosen], l);
				var text = items.Count == 0 ? l.T("_Onglet vide._", "_Empty tab._") : string.Join("\n", items.Select(Line));
				await FollowupAsync(embed: new EmbedBuilder().WithColor(Green)
					.WithTitle($"{chosen.Index}. {chosen.Name}")
					.WithDescription(Text.Ellipsize(text, 4000))
					.WithFooter(l.T($"{chosen.Items.Count}/{GuildBankService.SlotsPerTab} emplacements · relevé par {chosen.By}",
						$"{chosen.Items.Count}/{GuildBankService.SlotsPerTab} slots · recorded by {chosen.By}"))
					.WithTimestamp(DateTimeOffset.FromUnixTimeSeconds(chosen.At))
					.Build(), ephemeral: true);
				return;
			}
			var embed = new EmbedBuilder().WithColor(Green).WithTitle(l.T("Banque de guilde", "Guild bank"));
			if (known.Money is { } money)
			{
				embed.WithDescription($"💰 **{GuildBankService.FormatMoney(money, l)}** · {Seen(known.MoneyAt)}");
			}
			foreach (var t in known.Tabs.Take(10))
			{
				var top = GuildBankService.Totals([t], l).OrderByDescending(i => i.Total).Take(5).Select(i => $"{i.Name} ×{i.Total}");
				embed.AddField($"{t.Index}. {t.Name} · {t.Items.Count}/{GuildBankService.SlotsPerTab}",
					Clip(l.T($"Relevé par {t.By} {Seen(t.At)}", $"Recorded by {t.By} {Seen(t.At)}") + "\n" + string.Join(", ", top), 1024));
			}
			if (known.TabCount > known.Tabs.Count)
			{
				embed.WithFooter(l.T($"{known.TabCount - known.Tabs.Count} onglet(s) non affiché(s) : jamais relevé(s), ou réservé(s) à d'autres rangs.",
					$"{known.TabCount - known.Tabs.Count} tab(s) not shown: never recorded, or reserved to other ranks."));
			}
			await FollowupAsync(embed: embed.Build(), ephemeral: true);
		}

		[SlashCommand("search", "Find an item in the guild bank")]
		public async Task SearchAsync([Summary("item", "Name of the item (part of it)"), Autocomplete(typeof(BankItemAutocompleteHandler))] string item)
		{
			await DeferAsync(ephemeral: true);
			var viewer = await ViewerAsync();
			if (await bank.GetForAsync(viewer) is null)
			{
				await FollowupAsync(NeverRecorded(), ephemeral: true);
				return;
			}
			var found = await bank.SearchAsync(viewer, item);
			if (found.Count == 0)
			{
				await FollowupAsync(l.T($"Aucun objet « {item.Trim()} » dans la banque.", $"No “{item.Trim()}” in the bank."), ephemeral: true);
				return;
			}
			var lines = found.Take(25).Select(i => Line(i) + " — " + string.Join(", ", i.Tabs.Select(t => $"{t.Tab} : {t.Count}")));
			await FollowupAsync(embed: new EmbedBuilder().WithColor(Green)
				.WithTitle(l.T($"Banque de guilde · « {item.Trim()} »", $"Guild bank · “{item.Trim()}”"))
				.WithDescription(Text.Ellipsize(string.Join("\n", lines), 4000))
				.Build(), ephemeral: true);
		}
	}
}
