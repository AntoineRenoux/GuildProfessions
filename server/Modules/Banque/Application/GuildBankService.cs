using System.Text.Json;
using GuildProfessions.Server.Contracts;
using GuildProfessions.Server.Data;
using GuildProfessions.Server.Modules.Annuaire.Contracts;
using GuildProfessions.Server.Shared;
using GuildProfessions.Server.Shared.Modules;
using Microsoft.EntityFrameworkCore;

namespace GuildProfessions.Server.Modules.Banque.Application;

/// <summary>
/// Banque de guilde : un membre qui ouvre la banque en jeu en relève le
/// contenu exact (onglets qu'il peut voir, or), le compagnon l'envoie au
/// prochain /reload, et l'export le redistribue à tous les addons de la
/// guilde. Chaque onglet garde son relevé le plus récent : un membre qui ne
/// voit pas un onglet n'efface pas ce qu'un autre en a relevé.
/// </summary>
public sealed class GuildBankService(AppDbContext db, IAnnuaire annuaire, IDataVersion dataVersion, BotLocalizer l)
{
	public const int MaxTabs = 8;
	public const int SlotsPerTab = 98;
	public const int MaxRank = 20;
	private const int MaxStack = 10_000;

	/// <summary>Relevé daté de plus d'un jour dans le futur : horloge du poste fausse, ignoré.</summary>
	private static readonly long ClockSkew = (long)TimeSpan.FromDays(1).TotalSeconds;

	private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	/// <summary>Garde les emplacements valides d'un onglet : un objet par emplacement, quantités et textes bornés.</summary>
	public static List<UploadGuildBankItem> CleanItems(IEnumerable<UploadGuildBankItem>? items) => (items ?? [])
		.Where(i => i.Slot is >= 1 and <= SlotsPerTab && i.ItemId > 0 && i.Count > 0)
		.GroupBy(i => i.Slot).Select(g => g.First())
		.OrderBy(i => i.Slot)
		.Select(i => i with
		{
			Count = Math.Min(i.Count, MaxStack),
			Name = Text.Clip(i.Name, 100),
			Quality = i.Quality is >= 0 and <= 8 ? i.Quality : null,
			Link = Text.Clip(i.Link, 250) is { } link && link.StartsWith("item:", StringComparison.Ordinal) ? link : null,
		})
		.ToList();

	public static List<ExportGuildBankTabDto> ReadTabs(string? json) => ReadJson<ExportGuildBankTabDto>(json);

	public static List<GuildBankAccessDto> ReadAccess(string? json) => ReadJson<GuildBankAccessDto>(json);

	private static List<T> ReadJson<T>(string? json)
	{
		if (string.IsNullOrEmpty(json))
		{
			return [];
		}
		try
		{
			return JsonSerializer.Deserialize<List<T>>(json) ?? [];
		}
		catch (JsonException)
		{
			return []; // colonne corrompue : comme si rien n'était relevé
		}
	}

	/// <summary>Relevés de l'envoi faits par un de ses personnages ; un onglet ne remplace que plus ancien que lui.</summary>
	public async Task<List<string>> ApplyUploadAsync(UploadContext context, CancellationToken ct = default)
	{
		var warnings = new List<string>();
		// Une chaîne collée à la main sur Discord ne garantit rien : la banque n'en vient jamais.
		if (context.Payload.GuildBanks is not { Count: > 0 } uploads || context.Source == UploadSource.DiscordImport)
		{
			return warnings;
		}
		var identity = await annuaire.UploadIdentityAsync(context, ct);
		var bank = await db.GuildBanks.SingleOrDefaultAsync(ct);
		var tabs = ReadTabs(bank?.TabsJson).ToDictionary(t => t.Index);
		var access = ReadAccess(bank?.AccessJson).ToDictionary(a => a.Rank);
		var horizon = Now() + ClockSkew;
		var changed = false;

		foreach (var upload in uploads.Where(u => u.At > 0 && u.At <= horizon).OrderBy(u => u.At))
		{
			if (!identity.Owns(upload.By))
			{
				warnings.Add(l.T($"Banque de guilde relevée par {upload.By} : personnage absent de cet envoi, relevé ignoré.",
					$"Guild bank recorded by {upload.By}: character missing from this upload, ignored."));
				continue;
			}
			if (bank is null)
			{
				bank = new GuildBank { TabsJson = "[]" };
				db.GuildBanks.Add(bank);
			}
			if (upload.At > bank.At)
			{
				bank.At = upload.At;
				if (upload.TabCount is >= 0 and <= MaxTabs)
				{
					bank.TabCount = upload.TabCount.Value;
				}
				changed = true;
			}
			if (upload.Money is >= 0 && upload.At > bank.MoneyAt)
			{
				bank.Money = upload.Money;
				bank.MoneyAt = upload.At;
				changed = true;
			}
			// Droits de vue : la dernière observation de chaque rang l'emporte.
			foreach (var seen in upload.Access ?? [])
			{
				if (seen.Rank is < 0 or > MaxRank || seen.At <= 0 || seen.At > horizon ||
					(access.TryGetValue(seen.Rank, out var knownAccess) && knownAccess.At >= seen.At))
				{
					continue;
				}
				access[seen.Rank] = seen with { Tabs = seen.Tabs.Where(t => t is >= 1 and <= MaxTabs).Distinct().Order().ToList() };
				changed = true;
			}
			foreach (var tab in upload.Tabs ?? [])
			{
				if (tab.Index is < 1 or > MaxTabs || tab.At <= 0 || tab.At > horizon ||
					(tabs.TryGetValue(tab.Index, out var known) && known.At >= tab.At))
				{
					continue;
				}
				tabs[tab.Index] = new ExportGuildBankTabDto(tab.Index,
					Text.Clip(tab.Name, 40) ?? l.T($"Onglet {tab.Index}", $"Tab {tab.Index}"),
					Text.Clip(tab.Icon, 200), upload.By, tab.At, CleanItems(tab.Items));
				changed = true;
			}
		}
		if (bank is null || !changed)
		{
			return warnings;
		}
		// Onglets au-delà du nombre acheté (relevé plus récent) : ils n'existent plus.
		var json = JsonSerializer.Serialize(tabs.Values
			.Where(t => bank.TabCount == 0 || t.Index <= bank.TabCount)
			.OrderBy(t => t.Index)
			.ToList());
		bank.TabsJson = json;
		bank.AccessJson = JsonSerializer.Serialize(access.Values.OrderBy(a => a.Rank).ToList());
		bank.UpdatedUtc = DateTime.UtcNow;
		await dataVersion.SaveAndBumpAsync(ct);
		return warnings;
	}

	/// <summary>Banque connue de la guilde courante, tous onglets compris ; null si personne ne l'a encore relevée.</summary>
	public async Task<ExportGuildBankDto?> GetAsync(CancellationToken ct = default)
	{
		var bank = await db.GuildBanks.AsNoTracking().SingleOrDefaultAsync(ct);
		if (bank is null)
		{
			return null;
		}
		return new ExportGuildBankDto(bank.Money, bank.MoneyAt, bank.TabCount, bank.At, ReadTabs(bank.TabsJson), ReadAccess(bank.AccessJson));
	}

	// ---- Droits de vue -----------------------------------------------------------------------

	/// <summary>Qui regarde la banque : tout (administrateur Discord), ou son meilleur rang dans la guilde (null : inconnu).</summary>
	public sealed record BankViewer(bool All, int? Rank);

	/// <summary>Meilleur rang du destinataire : rangs en base pour un membre identifié, rangs déclarés sinon.</summary>
	public async Task<BankViewer> ViewerAsync(ExportViewer viewer, CancellationToken ct = default)
	{
		if (viewer.SeesEverything)
		{
			return new BankViewer(true, 0);
		}
		IReadOnlyList<int> ranks = [];
		if (viewer.MemberId is { } memberId)
		{
			ranks = await annuaire.MemberRanksAsync(memberId, ct);
		}
		else if (viewer.DiscordId is { } discordId)
		{
			var actor = await annuaire.DiscordActorAsync(discordId, false, ct);
			ranks = actor.Characters.Where(c => c.Rank is not null).Select(c => c.Rank!.Value).ToList();
		}
		else if (viewer.DeclaredRanks is { } declared)
		{
			ranks = declared.Where(r => r is >= 0 and <= MaxRank).ToList();
		}
		return new BankViewer(false, ranks.Count > 0 ? ranks.Min() : null);
	}

	/// <summary>
	/// Un rang peut-il voir cet onglet ? Le maître de guilde voit tout ; un rang
	/// observé en jeu voit ce qu'il a vu ; sinon il voit ce qu'un rang plus bas
	/// (numéro plus grand) a pu voir. Faute d'observation, l'onglet reste caché.
	/// Rang inconnu : celui du rang le plus bas connu de la guilde.
	/// </summary>
	public static bool CanView(int? rank, int tab, IReadOnlyCollection<GuildBankAccessDto> access, int? lowestRank)
	{
		var r = rank ?? lowestRank ?? (access.Count > 0 ? access.Max(a => a.Rank) : null);
		if (r is null)
		{
			return false;
		}
		if (r == 0)
		{
			return true;
		}
		if (access.FirstOrDefault(a => a.Rank == r) is { } own)
		{
			return own.Tabs.Contains(tab);
		}
		return access.Any(a => a.Rank > r && a.Tabs.Contains(tab));
	}

	/// <summary>La banque telle que ce destinataire a le droit de la voir : les onglets réservés à d'autres rangs en sont retirés.</summary>
	public async Task<ExportGuildBankDto?> GetForAsync(BankViewer viewer, CancellationToken ct = default)
	{
		var bank = await GetAsync(ct);
		if (bank is null || viewer.All)
		{
			return bank;
		}
		var access = bank.Access ?? [];
		var lowest = viewer.Rank is null ? await annuaire.LowestRankAsync(ct) : null;
		return bank with { Tabs = bank.Tabs.Where(t => CanView(viewer.Rank, t.Index, access, lowest)).ToList() };
	}

	public async Task<ExportGuildBankDto?> GetForAsync(ExportViewer viewer, CancellationToken ct = default) =>
		await GetForAsync(await ViewerAsync(viewer, ct), ct);

	/// <summary>Un objet de la banque, toutes piles réunies, avec sa quantité par onglet.</summary>
	public sealed record BankItem(int ItemId, string Name, int? Quality, int Total, List<(string Tab, int Count)> Tabs);

	/// <summary>Objets d'un onglet (ou de toute la banque), réunis par objet, par nom.</summary>
	public static List<BankItem> Totals(IEnumerable<ExportGuildBankTabDto> tabs, BotLocalizer l) => tabs
		.SelectMany(t => t.Items.Select(i => (Tab: t.Name, Item: i)))
		.GroupBy(x => x.Item.ItemId)
		.Select(g =>
		{
			var first = g.First().Item;
			return new BankItem(g.Key, first.Name ?? l.T($"Objet #{g.Key}", $"Item #{g.Key}"), first.Quality, g.Sum(x => x.Item.Count),
				g.GroupBy(x => x.Tab).Select(t => (t.Key, t.Sum(x => x.Item.Count))).ToList());
		})
		.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
		.ToList();

	/// <summary>Objets dont le nom contient le texte cherché, dans toute la banque.</summary>
	public async Task<List<BankItem>> SearchAsync(BankViewer viewer, string text, CancellationToken ct = default)
	{
		var bank = await GetForAsync(viewer, ct);
		var typed = text.Trim();
		return bank is null || typed.Length == 0
			? []
			: Totals(bank.Tabs, l).Where(i => i.Name.Contains(typed, StringComparison.CurrentCultureIgnoreCase)).ToList();
	}

	/// <summary>Or en po, pa, pc (« 1 234 po 5 pa 6 pc »).</summary>
	public static string FormatMoney(long copper, BotLocalizer l)
	{
		var gold = copper / 10_000;
		var silver = copper / 100 % 100;
		var rest = copper % 100;
		var parts = new List<string>();
		if (gold > 0)
		{
			parts.Add($"{gold:#,0} {l.T("po", "g")}".Replace(' ', ' ').Replace(' ', ' '));
		}
		if (silver > 0)
		{
			parts.Add($"{silver} {l.T("pa", "s")}");
		}
		if (rest > 0 || parts.Count == 0)
		{
			parts.Add($"{rest} {l.T("pc", "c")}");
		}
		return string.Join(" ", parts);
	}
}
