using GuildProfessions.Server.Contracts;
using GuildProfessions.Server.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GuildProfessions.Server.Tests;

/// <summary>Banque de guilde : relevés faits en jeu, fusionnés onglet par onglet, redistribués par l'export.</summary>
public sealed class GuildBankTests : IDisposable
{
	private static readonly long Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	private readonly SqliteConnection _connection;
	private readonly AppDbContext _db;
	private readonly GuildContext _guild = new();
	private readonly TestModules _modules;
	private readonly GuildBankService _bank;

	public GuildBankTests()
	{
		_connection = new SqliteConnection("Data Source=:memory:");
		_connection.Open();
		_db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options, _guild);
		_db.Database.EnsureCreated();
		_guild.Use(TestGuilds.Create(_db, "FORMER HOPE", "former-hope"));
		_modules = TestModules.For(_db, _guild);
		_bank = _modules.Bank;
	}

	public void Dispose()
	{
		_modules.Dispose();
		_db.Dispose();
		_connection.Dispose();
	}

	private static UploadGuildBankItem Item(int slot, int id, int count, string name) =>
		new(slot, id, count, name, 2, $"item:{id}::::::::60:::::");

	private static UploadGuildBankTab Tab(int index, long at, params UploadGuildBankItem[] items) =>
		new(index, $"Onglet {index}", "133784", at, [.. items]);

	// Par l'ingestion complète, comme un compagnon : le personnage qui a relevé la banque est dans l'envoi.
	private Task<UploadOutcome> Upload(string by, UploadGuildBank bank, UploadSource source = UploadSource.GuildToken) =>
		_modules.Ingestion.IngestAsync(null, new UploadPayload([new UploadCharacter(by, "MAGE", null, null, null, 60, [])], GuildBanks: [bank]),
			source);

	[Fact]
	public async Task Upload_Should_StoreTheExactContent_AndExportIt()
	{
		var before = await _modules.DataVersion.CurrentAsync();
		await Upload("Thorgal Marteau", new UploadGuildBank("Thorgal Marteau", Now, 2, 1_234_567,
			[Tab(1, Now, Item(1, 13444, 20, "Potion de mana majeure"), Item(5, 13444, 5, "Potion de mana majeure")), Tab(2, Now)]));

		var bank = await _bank.GetAsync();
		Assert.NotNull(bank);
		Assert.Equal((1_234_567L, 2), (bank.Money, bank.TabCount));
		Assert.Equal([1, 2], bank.Tabs.Select(t => t.Index));
		Assert.Equal("Thorgal Marteau", bank.Tabs[0].By);
		Assert.Equal([1, 5], bank.Tabs[0].Items.Select(i => i.Slot));
		Assert.Empty(bank.Tabs[1].Items);
		Assert.True(await _modules.DataVersion.CurrentAsync() > before, "les compagnons doivent retélécharger l'export");

		var export = (await _modules.Export.BuildAsync(new ExportViewer(SeesEverything: true))).Export;
		Assert.Equal(25, export.GuildBank!.Tabs[0].Items.Sum(i => i.Count));
		Assert.Equal("item:13444::::::::60:::::", export.GuildBank.Tabs[0].Items[0].Link);
	}

	[Fact]
	public async Task EachTab_Should_KeepItsMostRecentReading()
	{
		await Upload("Thorgal Marteau", new UploadGuildBank("Thorgal Marteau", Now - 100, 3, 500,
			[Tab(1, Now - 100, Item(1, 1, 1, "Ancien")), Tab(3, Now - 100, Item(1, 3, 1, "Onglet des officiers"))]));
		// Un membre qui ne voit pas l'onglet 3 : il ne l'efface pas, l'onglet 1 est remplacé.
		await Upload("Nayra Solen", new UploadGuildBank("Nayra Solen", Now, 3, 800, [Tab(1, Now, Item(2, 2, 4, "Récent"))]));
		// Relevé plus ancien arrivé en retard : rien ne bouge.
		await Upload("Elaria Brume", new UploadGuildBank("Elaria Brume", Now - 500, 3, 1, [Tab(1, Now - 500, Item(1, 9, 9, "Périmé"))]));

		var bank = await _bank.GetAsync();
		Assert.Equal(800, bank!.Money);
		Assert.Equal("Récent", bank.Tabs.Single(t => t.Index == 1).Items.Single().Name);
		Assert.Equal("Onglet des officiers", bank.Tabs.Single(t => t.Index == 3).Items.Single().Name);
		Assert.Equal("Thorgal Marteau", bank.Tabs.Single(t => t.Index == 3).By);
	}

	[Fact]
	public async Task Upload_Should_CleanTheReading()
	{
		await Upload("Thorgal Marteau", new UploadGuildBank("Thorgal Marteau", Now, 9, -5,
		[
			Tab(1, Now, Item(0, 1, 1, "Hors banque"), Item(99, 1, 1, "Hors banque"), Item(3, 0, 1, "Sans objet"),
				Item(4, 7, 50_000, "Pile énorme"), Item(4, 8, 1, "Même emplacement"), new UploadGuildBankItem(6, 8, 1, null, 99, "|cff[lien]")),
			Tab(9, Now, Item(1, 1, 1, "Onglet inexistant")),
			Tab(2, Now + 10 * 86400, Item(1, 1, 1, "Horloge fausse")),
		]));

		var bank = await _bank.GetAsync();
		Assert.Null(bank!.Money);
		Assert.Equal(0, bank.TabCount);
		var tab = Assert.Single(bank.Tabs);
		Assert.Equal([4, 6], tab.Items.Select(i => i.Slot));
		Assert.Equal(10_000, tab.Items[0].Count);
		Assert.Null(tab.Items[1].Quality);
		Assert.Null(tab.Items[1].Link);
	}

	[Fact]
	public async Task Upload_Should_IgnoreReadingsNotMadeByTheUploader_OrPastedOnDiscord()
	{
		var outcome = await Upload("Thorgal Marteau", new UploadGuildBank("Kael Fourbe", Now, 1, 100, [Tab(1, Now, Item(1, 1, 1, "x"))]));
		Assert.Contains(outcome.Result.Warnings, w => w.Contains("Kael Fourbe"));
		await Upload("Thorgal Marteau", new UploadGuildBank("Thorgal Marteau", Now, 1, 100, [Tab(1, Now, Item(1, 1, 1, "x"))]),
			UploadSource.DiscordImport);

		Assert.Null(await _bank.GetAsync());
	}

	[Fact]
	public async Task FewerTabs_Should_DropTheTabsThatNoLongerExist()
	{
		await Upload("Thorgal Marteau", new UploadGuildBank("Thorgal Marteau", Now - 10, 3, 0,
			[Tab(1, Now - 10), Tab(2, Now - 10), Tab(3, Now - 10)]));
		await Upload("Thorgal Marteau", new UploadGuildBank("Thorgal Marteau", Now, 2, 0, [Tab(1, Now)]));

		Assert.Equal([1, 2], (await _bank.GetAsync())!.Tabs.Select(t => t.Index));
	}

	[Fact]
	public async Task Search_Should_AddUpStacksAcrossTabs()
	{
		await Upload("Thorgal Marteau", new UploadGuildBank("Thorgal Marteau", Now, 2, 0,
		[
			Tab(1, Now, Item(1, 13444, 20, "Potion de mana majeure"), Item(2, 13446, 3, "Potion de soins majeure")),
			Tab(2, Now, Item(7, 13444, 15, "Potion de mana majeure")),
		]));

		var all = new GuildBankService.BankViewer(true, 0);
		var found = await _bank.SearchAsync(all, "mana");
		var potion = Assert.Single(found);
		Assert.Equal(35, potion.Total);
		Assert.Equal([("Onglet 1", 20), ("Onglet 2", 15)], potion.Tabs);
		Assert.Empty(await _bank.SearchAsync(all, "épée"));
	}

	[Fact]
	public async Task Bank_Should_StayInItsGuild()
	{
		await Upload("Thorgal Marteau", new UploadGuildBank("Thorgal Marteau", Now, 1, 42, [Tab(1, Now, Item(1, 1, 1, "x"))]));
		var other = new GuildContext();
		using var otherDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options, other);
		other.Use(TestGuilds.Create(otherDb, "AUTRE GUILDE", "autre"));
		using var otherModules = TestModules.For(otherDb, other);

		Assert.Null(await otherModules.Bank.GetAsync());
		Assert.Null((await otherModules.Export.BuildAsync()).Export.GuildBank);
		Assert.NotNull(await _bank.GetAsync());
	}

	// ---- Droits de vue -------------------------------------------------------------------------

	private static GuildBankAccessDto Sees(int rank, params int[] tabs) => new(rank, Now, [.. tabs]);

	// Banque de trois onglets : l'onglet 3 est réservé aux officiers (rang 1) ; les membres (rang 4) voient 1 et 2.
	private Task UploadOfficerBank() => Upload("Thorgal Marteau", new UploadGuildBank("Thorgal Marteau", Now, 3, 100,
		[Tab(1, Now, Item(1, 1, 1, "Potion")), Tab(2, Now), Tab(3, Now, Item(1, 19019, 1, "Serre-tonnerre"))],
		[Sees(1, 1, 2, 3), Sees(4, 1, 2)]));

	private async Task<List<int>> ExportedTabs(ExportViewer viewer) =>
		(await _modules.Export.BuildAsync(viewer)).Export.GuildBank!.Tabs.Select(t => t.Index).ToList();

	[Fact]
	public async Task Export_Should_OnlyCarryTheTabsTheDeclaredRankCanSee()
	{
		await UploadOfficerBank();

		Assert.Equal([1, 2, 3], await ExportedTabs(new ExportViewer(DeclaredRanks: [4, 1])));
		Assert.Equal([1, 2], await ExportedTabs(new ExportViewer(DeclaredRanks: [4])));
		Assert.Equal([1, 2], await ExportedTabs(new ExportViewer(DeclaredRanks: [2])));  // rang jamais observé : comme un rang plus bas
		Assert.Empty(await ExportedTabs(new ExportViewer(DeclaredRanks: [6])));          // plus bas que tout ce qui est observé
		Assert.Equal([1, 2, 3], await ExportedTabs(new ExportViewer(DeclaredRanks: [0]))); // maître de guilde
		Assert.Equal([1, 2], await ExportedTabs(ExportViewer.Unknown));                  // inconnu : le rang le plus bas connu
		Assert.Equal([1, 2, 3], await ExportedTabs(new ExportViewer(SeesEverything: true)));
		var export = (await _modules.Export.BuildAsync(new ExportViewer(DeclaredRanks: [4]))).Export.GuildBank!;
		Assert.Equal(2, export.Access!.Count); // l'addon en a besoin pour cacher aussi selon le personnage connecté
	}

	[Fact]
	public async Task LatestObservation_Of_ARank_Should_Win()
	{
		await UploadOfficerBank();
		// Les officiers perdent l'accès à l'onglet 3, relevé plus tard par un officier.
		await Upload("Nayra Solen", new UploadGuildBank("Nayra Solen", Now + 10, 3, 100, [], [new GuildBankAccessDto(1, Now + 10, [1, 2])]));
		await Upload("Elaria Brume", new UploadGuildBank("Elaria Brume", Now - 10, 3, 100, [], [new GuildBankAccessDto(1, Now - 10, [1, 2, 3])]));

		Assert.Equal([1, 2], await ExportedTabs(new ExportViewer(DeclaredRanks: [1])));
		Assert.Equal(3, (await _bank.GetAsync())!.Tabs.Count); // le contenu reste connu, seulement caché
	}

	[Fact]
	public async Task Member_Should_SeeTheTabsOfTheRankRecordedForTheirCharacters()
	{
		await UploadOfficerBank();
		// Rang relevé avant la liaison (token de guilde, personnage pas encore lié) : il compte sur Discord et pour l'export du membre.
		await _modules.Ingestion.IngestAsync(null, new UploadPayload([
			new UploadCharacter("Nayra Solen", "PRIEST", null, null, null, 60, [], Rank: 1),
			new UploadCharacter("Kael Fourbe", "ROGUE", null, null, null, 60, [], Rank: 4)]), UploadSource.GuildToken);
		await _modules.Roster.LinkCharacterAsync("10", "nayra", "Nayra Solen");
		await _modules.Roster.LinkCharacterAsync("20", "kael", "Kael Fourbe");

		var officer = await _bank.ViewerAsync(new ExportViewer(DiscordId: "10"));
		var member = await _bank.ViewerAsync(new ExportViewer(DiscordId: "20"));
		Assert.Equal([1, 2, 3], (await _bank.GetForAsync(officer))!.Tabs.Select(t => t.Index));
		Assert.Equal([1, 2], (await _bank.GetForAsync(member))!.Tabs.Select(t => t.Index));
		Assert.Empty(await _bank.SearchAsync(member, "Serre"));
		Assert.Single(await _bank.SearchAsync(officer, "Serre"));
		Assert.Equal(3, (await _bank.GetForAsync(await _bank.ViewerAsync(new ExportViewer(DiscordId: "30", SeesEverything: true))))!.Tabs.Count);
	}

	[Fact]
	public async Task GuildToken_Should_NotRaiseTheRankOfALinkedCharacter()
	{
		Task Declare(int rank) => _modules.Ingestion.IngestAsync(null,
			new UploadPayload([new UploadCharacter("Kael Fourbe", "ROGUE", null, null, null, 60, [], Rank: rank)]), UploadSource.GuildToken);
		await Declare(4);
		await _modules.Roster.LinkCharacterAsync("20", "kael", "Kael Fourbe");

		await Declare(0); // le token de guilde est partagé : il ne peut pas se donner un meilleur rang
		Assert.Equal(4, (await _modules.Get<IAnnuaire>().DiscordActorAsync("20", false)).Characters.Single().Rank);
		await Declare(5); // une rétrogradation passe
		Assert.Equal(5, (await _modules.Get<IAnnuaire>().DiscordActorAsync("20", false)).Characters.Single().Rank);
	}

	[Theory]
	[InlineData(0, "0 pc")]
	[InlineData(1_234_567, "123 po 45 pa 67 pc")]
	[InlineData(50_000, "5 po")]
	public void Money_Should_BeWrittenInGoldSilverCopper(long copper, string expected) =>
		Assert.Equal(expected, GuildBankService.FormatMoney(copper, BotLocalizer.For(BotLanguage.French)));
}
