using System.Globalization;
using System.Text;
using GuildProfessions.Companion.Lua;

namespace GuildProfessions.Companion;

/// <summary>
/// Banque de guilde : lecture des relevés faits en jeu (GuildkeepDB.guildBanks),
/// répartition entre guildes et écriture dans Data.lua. À part du reste : une
/// erreur ici ne touche pas aux autres données.
/// </summary>
public static class GuildBankLua
{
	// Les onglets sont rangés par numéro : WoW écrit une suite 1, 2, 3 comme une liste,
	// et des numéros à trous comme des clés ; chaque onglet porte aussi son numéro.
	private static IEnumerable<LuaTable> Tables(LuaTable? table) =>
		table is null ? [] : table.Items.Concat(table.Map.Values).Select(v => v.AsTable()).OfType<LuaTable>();

	private static List<UploadGuildBankItem> ReadItems(LuaTable? items) => Tables(items)
		.Where(i => i.GetInt("slot") is not null && i.GetInt("id") is not null)
		.Select(i => new UploadGuildBankItem(i.GetInt("slot")!.Value, i.GetInt("id")!.Value, i.GetInt("count") ?? 1,
			i.GetString("name"), i.GetInt("quality"), i.GetString("link")))
		.OrderBy(i => i.Slot)
		.ToList();

	// access = { [rang] = { rank, at, tabs = { numéros } } } : onglets que chaque rang peut voir, observés en jeu.
	private static List<GuildBankAccessDto>? ReadAccess(LuaTable? access)
	{
		var list = Tables(access)
			.Where(a => a.GetInt("rank") is >= 0 && a.GetLong("at") is not null)
			.Select(a => new GuildBankAccessDto(a.GetInt("rank")!.Value, a.GetLong("at")!.Value,
				(a.GetTable("tabs")?.Items ?? []).Select(t => t.AsInt()).OfType<int>().ToList()))
			.OrderBy(a => a.Rank)
			.ToList();
		return list.Count > 0 ? list : null;
	}

	/// <summary>
	/// GuildkeepDB.guildBanks : [guilde] = { guild, by, at, tabCount, money, moneyAt,
	/// tabs = { [n] = { index, name, icon, at, by, items = { { slot, id, count, name, quality, link } } } } }.
	/// Un relevé par personnage : les onglets lus par un autre personnage du compte
	/// partent sous son nom (le serveur vérifie que chacun est bien dans l'envoi).
	/// </summary>
	public static List<UploadGuildBank>? Read(LuaTable db)
	{
		var banks = new List<UploadGuildBank>();
		foreach (var store in (IEnumerable<LuaValue>?)db.GetTable("guildBanks")?.Map.Values ?? [])
		{
			if (store.AsTable() is not { } bank)
			{
				continue;
			}
			var by = bank.GetString("by");
			var tabs = Tables(bank.GetTable("tabs"))
				.Where(t => t.GetInt("index") is not null && t.GetString("by") is not null && t.GetLong("at") is not null)
				.Select(t => (By: t.GetString("by")!, Tab: new UploadGuildBankTab(t.GetInt("index")!.Value, t.GetString("name"),
					t.GetString("icon"), t.GetLong("at")!.Value, ReadItems(t.GetTable("items")))))
				.ToList();
			// Le dernier à avoir ouvert la banque porte aussi l'or et le nombre d'onglets.
			if (by is not null && bank.GetLong("at") is { } opened)
			{
				// L'or peut avoir été relu après l'ouverture (dépôt d'or) : le relevé prend l'heure la plus récente.
				var at = Math.Max(opened, bank.GetLong("moneyAt") ?? 0);
				banks.Add(new UploadGuildBank(by, at, bank.GetInt("tabCount"), bank.GetLong("money"),
					tabs.Where(t => t.By == by).Select(t => t.Tab).OrderBy(t => t.Index).ToList(), ReadAccess(bank.GetTable("access"))));
			}
			foreach (var group in tabs.Where(t => t.By != by).GroupBy(t => t.By))
			{
				banks.Add(new UploadGuildBank(group.Key, group.Max(t => t.Tab.At), null, null,
					group.Select(t => t.Tab).OrderBy(t => t.Index).ToList()));
			}
		}
		return banks.Count == 0 ? null : banks;
	}

	/// <summary>Part d'une guilde : les relevés faits par ses personnages.</summary>
	public static List<UploadGuildBank>? ForGuild(List<UploadGuildBank>? banks, Func<string?, bool> mine)
	{
		var part = banks?.Where(b => mine(b.By)).ToList();
		return part is { Count: > 0 } ? part : null;
	}

	/// <summary>Section guildBank = { money, moneyAt, tabCount, at, tabs = { … } } de Data.lua.</summary>
	public static void Append(StringBuilder builder, ExportDto export, string indent, Func<string, string> quote)
	{
		if (export.GuildBank is not { } bank)
		{
			return; // jamais relevée, ou module absent de l'export : l'addon affiche son état vide
		}
		string N(long value) => value.ToString(CultureInfo.InvariantCulture);
		var i1 = indent + "\t";
		var i2 = indent + "\t\t";
		var i3 = indent + "\t\t\t";
		builder.Append($"{indent}guildBank = {{ moneyAt = {N(bank.MoneyAt)}, tabCount = {bank.TabCount}, at = {N(bank.At)}");
		if (bank.Money is { } money)
		{
			builder.Append($", money = {N(money)}");
		}
		builder.AppendLine(",");
		builder.AppendLine($"{i1}tabs = {{");
		foreach (var tab in bank.Tabs)
		{
			builder.Append($"{i2}{{ index = {tab.Index}, name = {quote(tab.Name)}, by = {quote(tab.By)}, at = {N(tab.At)}");
			if (tab.Icon is not null)
			{
				builder.Append($", icon = {quote(tab.Icon)}");
			}
			builder.AppendLine(", items = {");
			foreach (var item in tab.Items)
			{
				builder.Append($"{i3}{{ slot = {item.Slot}, id = {item.ItemId}, count = {item.Count}");
				if (item.Quality is not null)
				{
					builder.Append($", quality = {item.Quality}");
				}
				if (item.Name is not null)
				{
					builder.Append($", name = {quote(item.Name)}");
				}
				if (item.Link is not null)
				{
					builder.Append($", link = {quote(item.Link)}");
				}
				builder.AppendLine(" },");
			}
			builder.AppendLine($"{i2}}} }},");
		}
		builder.AppendLine($"{i1}}},");
		builder.Append($"{i1}access = {{ ");
		builder.Append(string.Join(", ", (bank.Access ?? []).Select(a =>
			$"{{ rank = {a.Rank}, at = {N(a.At)}, tabs = {{ {string.Join(", ", a.Tabs)} }} }}")));
		builder.AppendLine(" },");
		builder.AppendLine($"{indent}}},");
	}
}
