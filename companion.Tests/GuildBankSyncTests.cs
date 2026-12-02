using GuildProfessions.Companion;
using GuildProfessions.Companion.Lua;
using Xunit;

namespace GuildProfessions.Companion.Tests;

/// <summary>Banque de guilde : relevé lu dans les SavedVariables, envoyé à sa guilde, puis écrit dans Data.lua pour tous.</summary>
public sealed class GuildBankSyncTests
{
	// Tel que WoW l'écrit : onglets 1 et 2 en liste, onglet 4 (après un trou) sous sa clé.
	private const string Saved = """
		GuildkeepDB = {
			["characters"] = {
				["Thorgal Marteau"] = { ["guild"] = "FORMER HOPE", ["rank"] = 1 },
				["Thorgal Reroll"] = { ["guild"] = "FORMER HOPE", ["rank"] = 4 },
				["Mira Vent"] = { ["guild"] = "Les Autres", ["rank"] = 0 },
			},
			["guildBanks"] = {
				["former hope"] = {
					["guild"] = "FORMER HOPE", ["by"] = "Thorgal Marteau", ["at"] = 1000, ["tabCount"] = 4,
					["money"] = 1234567, ["moneyAt"] = 1010,
					["access"] = {
						[1] = { ["rank"] = 1, ["at"] = 1000, ["tabs"] = { 1, 4 } },
						[4] = { ["rank"] = 4, ["at"] = 900, ["tabs"] = { 2 } },
					},
					["tabs"] = {
						{
							["index"] = 1, ["name"] = "Consommables", ["icon"] = "133784", ["at"] = 1001, ["by"] = "Thorgal Marteau",
							["items"] = {
								{ ["slot"] = 8, ["id"] = 13446, ["count"] = 5, ["name"] = "Potion de soins majeure", ["quality"] = 1 },
								{ ["slot"] = 1, ["id"] = 13444, ["count"] = 20, ["name"] = "Potion de mana \"majeure\"", ["quality"] = 1, ["link"] = "item:13444::::::::60:::::" },
							},
						}, -- [1]
						{
							["index"] = 2, ["name"] = "Composants", ["at"] = 900, ["by"] = "Thorgal Reroll", ["items"] = {},
						}, -- [2]
						[4] = {
							["index"] = 4, ["name"] = "Officiers", ["at"] = 1002, ["by"] = "Thorgal Marteau",
							["items"] = { { ["slot"] = 1, ["id"] = 19019, ["count"] = 1, ["quality"] = 5 } },
						},
					},
				},
				["les autres"] = {
					["guild"] = "Les Autres", ["by"] = "Mira Vent", ["at"] = 500, ["tabCount"] = 1,
					["tabs"] = { { ["index"] = 1, ["name"] = "Tout", ["at"] = 501, ["by"] = "Mira Vent", ["items"] = {} } },
				},
			},
		}
		""";

	[Fact]
	public void BuildPayload_Should_ReadEveryTab_AndGroupThemByReader()
	{
		var banks = SavedVariablesReader.BuildPayload(Saved)!.GuildBanks!;

		var main = banks.Single(b => b.By == "Thorgal Marteau");
		Assert.Equal((1010L, 4, 1234567L), (main.At, main.TabCount, main.Money!.Value));
		Assert.Equal([1, 4], main.Tabs!.Select(t => t.Index));
		var consumables = main.Tabs![0];
		Assert.Equal([1, 8], consumables.Items!.Select(i => i.Slot));
		Assert.Equal("item:13444::::::::60:::::", consumables.Items![0].Link);
		Assert.Equal(5, main.Tabs![1].Items!.Single().Quality);
		Assert.Equal([(1, 1000L, new[] { 1, 4 }), (4, 900L, new[] { 2 })],
			main.Access!.Select(a => (a.Rank, a.At, a.Tabs.ToArray())));

		// Onglet lu par un autre personnage du compte : son propre relevé, sans or ni nombre d'onglets.
		var reroll = banks.Single(b => b.By == "Thorgal Reroll");
		Assert.Equal((900L, null, null), (reroll.At, reroll.TabCount, reroll.Money));
		Assert.Equal([2], reroll.Tabs!.Select(t => t.Index));
	}

	[Fact]
	public void Ranks_Should_BeReadPerCharacter_AndPerGuild()
	{
		var payload = SavedVariablesReader.BuildPayload(Saved)!;
		Assert.Equal(1, payload.Characters.Single(c => c.Name == "Thorgal Marteau").Rank);

		var ranks = SavedVariablesReader.GuildRanks(Saved);
		Assert.Equal([1, 4], ranks["former hope"].Order());
		Assert.Equal([0], ranks["Les Autres"]);
	}

	[Fact]
	public void DataLua_Should_BeRewritten_WhenTheDeclaredRanksChange()
	{
		var export = new ExportDto(7, DateTime.UtcNow, [], [], [], "FORMER HOPE") { ViewerRanks = [4] };
		var promoted = export with { ViewerRanks = [1, 4] };
		Assert.NotEqual(DataLuaWriter.Signature([export]), DataLuaWriter.Signature([promoted]));
		Assert.Equal(DataLuaWriter.Signature([export]), DataLuaWriter.Signature([export with { }]));
	}

	[Fact]
	public void Split_Should_SendEachBank_ToItsGuild()
	{
		var payload = SavedVariablesReader.BuildPayload(Saved)!;
		var guilds = new List<GuildEntry> { new() { Name = "FORMER HOPE", Token = "a" }, new() { Name = "Les Autres", Token = "b" } };

		var uploads = UploadSplitter.Split(payload, guilds, out _);

		Assert.Equal(["Thorgal Marteau", "Thorgal Reroll"],
			uploads.Single(u => u.Guild.Name == "FORMER HOPE").Payload.GuildBanks!.Select(b => b.By).Order());
		Assert.Equal(["Mira Vent"], uploads.Single(u => u.Guild.Name == "Les Autres").Payload.GuildBanks!.Select(b => b.By));
	}

	[Fact]
	public void NoBank_Should_SendNoBankSection()
	{
		var payload = SavedVariablesReader.BuildPayload("""GuildkeepDB = { ["characters"] = { ["Thorgal Marteau"] = { ["guild"] = "FORMER HOPE" } } }""");
		Assert.Null(payload!.GuildBanks);
	}

	[Fact]
	public void DataLua_Should_CarryTheBank_AndOmitItWhenUnknown()
	{
		var bank = new ExportGuildBankDto(1234567, 1010, 2, 1010,
		[
			new ExportGuildBankTabDto(1, "Consommables", "133784", "Thorgal Marteau", 1001,
				[new UploadGuildBankItem(1, 13444, 20, "Potion de mana \"majeure\"", 1, "item:13444::::::::60:::::"), new UploadGuildBankItem(8, 13446, 5, null, null, null)]),
			new ExportGuildBankTabDto(2, "Vide", null, "Nayra Solen", 900, []),
		], [new GuildBankAccessDto(4, 1000, [1, 2])]);
		var export = new ExportDto(1, DateTime.UtcNow, [], [], [], "FORMER HOPE", GuildBank: bank);

		var section = LuaParser.ParseSavedVariable(DataLuaWriter.Build([export]), "Guildkeep_ServerData").GetTable("guilds")!.Items[0].AsTable()!;
		var written = section.GetTable("guildBank")!;
		Assert.Equal((1234567L, 2, 1010L), (written.GetLong("money")!.Value, written.GetInt("tabCount")!.Value, written.GetLong("at")!.Value));
		var tabs = written.GetTable("tabs")!.Items.Select(t => t.AsTable()!).ToList();
		Assert.Equal([1, 2], tabs.Select(t => t.GetInt("index")!.Value));
		var potion = tabs[0].GetTable("items")!.Items[0].AsTable()!;
		Assert.Equal("Potion de mana \"majeure\"", potion.GetString("name"));
		Assert.Equal((1, 13444, 20), (potion.GetInt("slot")!.Value, potion.GetInt("id")!.Value, potion.GetInt("count")!.Value));
		Assert.Equal("item:13444::::::::60:::::", potion.GetString("link"));
		Assert.Empty(tabs[1].GetTable("items")!.Items);
		var access = written.GetTable("access")!.Items.Single().AsTable()!;
		Assert.Equal((4, 1000L), (access.GetInt("rank")!.Value, access.GetLong("at")!.Value));
		Assert.Equal([1, 2], access.GetTable("tabs")!.Items.Select(t => t.AsInt()!.Value));

		var without = LuaParser.ParseSavedVariable(DataLuaWriter.Build([export with { GuildBank = null }]), "Guildkeep_ServerData")
			.GetTable("guilds")!.Items[0].AsTable()!;
		Assert.Null(without.GetTable("guildBank"));
	}
}
