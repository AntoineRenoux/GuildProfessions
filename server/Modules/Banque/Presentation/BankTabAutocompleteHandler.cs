using Discord;
using Discord.Interactions;
using GuildProfessions.Server.Modules.Banque.Application;
using Discord.WebSocket;
using GuildProfessions.Server.Shared;
using GuildProfessions.Server.Shared.Modules;

namespace GuildProfessions.Server.Modules.Banque.Presentation;

/// <summary>Onglets de la banque relevés, dont le nom contient le texte tapé.</summary>
public sealed class BankTabAutocompleteHandler : AutocompleteHandler
{
	public override async Task<AutocompletionResult> GenerateSuggestionsAsync(
		IInteractionContext context, IAutocompleteInteraction autocompleteInteraction,
		IParameterInfo parameter, IServiceProvider services)
	{
		var bank = await services.GetRequiredService<GuildBankService>().GetForAsync(Viewer.Of(context));
		var typed = (autocompleteInteraction.Data.Current.Value?.ToString() ?? "").Trim();
		var suggestions = (bank?.Tabs ?? [])
			.Where(t => typed == "" || t.Name.Contains(typed, StringComparison.CurrentCultureIgnoreCase))
			.Take(25)
			.Select(t => new AutocompleteResult(Text.ForAutocomplete($"{t.Index}. {t.Name} · {t.Items.Count}/{GuildBankService.SlotsPerTab}"), t.Index.ToString()));
		return AutocompletionResult.FromSuccess(suggestions);
	}
}

/// <summary>Objets de la banque dont le nom contient le texte tapé.</summary>
public sealed class BankItemAutocompleteHandler : AutocompleteHandler
{
	public override async Task<AutocompletionResult> GenerateSuggestionsAsync(
		IInteractionContext context, IAutocompleteInteraction autocompleteInteraction,
		IParameterInfo parameter, IServiceProvider services)
	{
		var bank = services.GetRequiredService<GuildBankService>();
		var typed = (autocompleteInteraction.Data.Current.Value?.ToString() ?? "").Trim();
		var known = await bank.GetForAsync(Viewer.Of(context));
		var l = services.GetRequiredService<BotLocalizer>();
		var suggestions = GuildBankService.Totals(known?.Tabs ?? [], l)
			.Where(i => typed == "" || i.Name.Contains(typed, StringComparison.CurrentCultureIgnoreCase))
			.Take(25)
			.Select(i => new AutocompleteResult(Text.ForAutocomplete($"{i.Name} ×{i.Total}"), i.Name));
		return AutocompletionResult.FromSuccess(suggestions);
	}
}

/// <summary>Qui tape la commande : ses onglets visibles dépendent de son rang en jeu (administrateur du serveur : tout).</summary>
internal static class Viewer
{
	public static ExportViewer Of(IInteractionContext context) => new(DiscordId: context.User.Id.ToString(),
		SeesEverything: context.User is SocketGuildUser { GuildPermissions.ManageGuild: true });
}
