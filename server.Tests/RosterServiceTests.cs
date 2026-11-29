using GuildProfessions.Server.Contracts;
using GuildProfessions.Server.Data;
using GuildProfessions.Server.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GuildProfessions.Server.Tests;

public sealed class RosterServiceTests : IDisposable
{
	private readonly SqliteConnection _connection;
	private readonly AppDbContext _db;
	private readonly GuildContext _guild = new();
	private readonly TestModules _modules;
	private readonly RosterService _roster;

	public RosterServiceTests()
	{
		// SQLite en mémoire : le vrai provider (contraintes uniques comprises),
		// la connexion ouverte garde la base en vie le temps du test.
		_connection = new SqliteConnection("Data Source=:memory:");
		_connection.Open();
		var options = new DbContextOptionsBuilder<AppDbContext>()
			.UseSqlite(_connection)
			.Options;
		_db = new AppDbContext(options, _guild);
		_db.Database.EnsureCreated();
		_guild.Use(TestGuilds.Create(_db, "FORMER HOPE", "former-hope"));
		_modules = TestModules.For(_db, _guild);
		_roster = _modules.Roster;
	}

	public void Dispose()
	{
		_modules.Dispose();
		_db.Dispose();
		_connection.Dispose();
	}

	[Fact]
	public async Task SetProfessionFromDiscord_Should_CreateCharacterAndProfession_WhenUnknown()
	{
		var result = await _roster.SetProfessionFromDiscordAsync("42", "anto", "Thorgal", "Forge", 300, 300, "dispo mardi");

		Assert.True(result.IsSuccess);
		var profession = await _db.Professions.Include(p => p.Character).SingleAsync();
		Assert.Equal("Thorgal", profession.Character.Name);
		Assert.Equal("Forge", profession.Name);
		Assert.Equal(300, profession.SkillLevel);
		Assert.Equal("dispo mardi", profession.Note);
		Assert.Equal(DataSource.Discord, profession.Source);
	}

	[Fact]
	public async Task SetProfessionFromDiscord_Should_KeepScannedLevelButUpdateNote_WhenProfessionIsAddonSourced()
	{
		var member = await _roster.GetOrCreateMemberAsync("42", "anto");
		await _roster.ApplyUploadAsync(member, Payload("Thorgal", ("Forge", 287)));

		var result = await _roster.SetProfessionFromDiscordAsync("42", "anto", "Thorgal", "Forge", 150, 300, "note discord");

		Assert.True(result.IsSuccess);
		var profession = await _db.Professions.SingleAsync();
		Assert.Equal(287, profession.SkillLevel); // le scan prime, le 150 déclaré est ignoré
		Assert.Equal("note discord", profession.Note); // la note reste éditable via Discord
		Assert.Equal(DataSource.Addon, profession.Source);
	}

	[Fact]
	public async Task SetProfessionFromDiscord_Should_Refuse_WhenCharacterLinkedToAnotherMember()
	{
		await _roster.LinkCharacterAsync("42", "anto", "Thorgal");

		var result = await _roster.SetProfessionFromDiscordAsync("99", "intrus", "Thorgal", "Forge", 300, 300, null);

		Assert.False(result.IsSuccess);
		Assert.Empty(_db.Professions);
	}

	[Fact]
	public async Task ApplyUpload_Should_ReplaceProfessionsAndPreserveDiscordNote()
	{
		await _roster.SetProfessionFromDiscordAsync("42", "anto", "Elaria", "Couture", 200, 300, "sacs gratuits");
		await _roster.SetProfessionFromDiscordAsync("42", "anto", "Elaria", "Minage", 100, 300, null);
		var member = await _db.Members.SingleAsync();

		// Le scan ne remonte que Couture (Minage désappris), à un niveau plus frais.
		await _roster.ApplyUploadAsync(member, Payload("Elaria", ("Couture", 300)));

		var professions = await _db.Professions.ToListAsync();
		var couture = Assert.Single(professions);
		Assert.Equal("Couture", couture.Name);
		Assert.Equal(300, couture.SkillLevel);
		Assert.Equal("sacs gratuits", couture.Note); // la note Discord survit au scan
		Assert.Equal(DataSource.Addon, couture.Source);
	}

	[Fact]
	public async Task ApplyUpload_Should_UpdateDiscordCharacter_WhenNameCaseDiffers()
	{
		// Lié sur Discord en minuscules, puis scanné en jeu avec la casse du jeu :
		// un seul personnage, celui du membre, et pas de doublon.
		await _roster.LinkCharacterAsync("1", "bloodtry", "bloodtry war");
		var memberId = (await _db.Characters.SingleAsync()).MemberId;

		var result = await _roster.ApplyUploadAsync(null, Payload("Bloodtry War", ("Minage", 119)));

		Assert.True(result.Applied);
		var character = await _db.Characters.Include(c => c.Professions).SingleAsync();
		Assert.Equal(memberId, character.MemberId);
		Assert.Equal(119, character.Professions.Single().SkillLevel);
	}

	[Fact]
	public async Task LinkCharacter_Should_ReuseScannedCharacter_WhenNameCaseDiffers()
	{
		await _roster.ApplyUploadAsync(null, Payload("Bloodtry War", ("Minage", 119)));

		var result = await _roster.LinkCharacterAsync("1", "bloodtry", "bloodtry war");

		Assert.True(result.IsSuccess);
		var character = await _db.Characters.SingleAsync();
		Assert.Equal("Bloodtry War", character.Name);
		Assert.NotNull(character.MemberId);
	}

	[Fact]
	public async Task ApplyUpload_Should_UpdateLinkedCharacterWithoutClaiming_WhenSharedMode()
	{
		await _roster.LinkCharacterAsync("1", "proprietaire", "Thorgal");
		var linkedMemberId = (await _db.Characters.SingleAsync()).MemberId;

		// member null = upload partagé (token de guilde) : pas de contrôle de
		// propriété, pas de revendication.
		var result = await _roster.ApplyUploadAsync(null, Payload("Thorgal", ("Forge", 290)));

		Assert.True(result.Applied);
		Assert.Empty(result.Warnings);
		var character = await _db.Characters.Include(c => c.Professions).SingleAsync();
		Assert.Equal(linkedMemberId, character.MemberId); // le lien existant est conservé
		Assert.Equal(290, character.Professions.Single().SkillLevel);
	}

	[Fact]
	public async Task ApplyUpload_Should_SkipCharacter_WhenLinkedToAnotherMember()
	{
		await _roster.LinkCharacterAsync("1", "proprietaire", "Thorgal");
		var intrus = await _roster.GetOrCreateMemberAsync("2", "intrus");

		var result = await _roster.ApplyUploadAsync(intrus, Payload("Thorgal", ("Forge", 300)));

		Assert.Single(result.Warnings);
		Assert.Empty(_db.Professions);
	}

	[Fact]
	public async Task ApplyUpload_Should_StoreRecipes_AndBumpVersion()
	{
		var member = await _roster.GetOrCreateMemberAsync("42", "anto");
		var before = await _modules.DataVersion.CurrentAsync();

		var payload = new UploadPayload([
			new UploadCharacter("Grimbart", "PALADIN", "Human", 1, 2, 60, [
				new UploadProfession("Alchimie", 295, 300, "2026-10-07 12:00", [
					new UploadRecipe(17187, "Transmutation : arcanite"),
					new UploadRecipe(17635, "Flacon des Titans"),
				]),
			]),
		]);
		var result = await _roster.ApplyUploadAsync(member, payload);

		Assert.True(result.Applied);
		Assert.Equal(before + 1, result.Version);
		var recipes = await _db.Recipes.OrderBy(r => r.SpellId).ToListAsync();
		Assert.Equal(2, recipes.Count);
		Assert.Equal("Transmutation : arcanite", recipes[0].Name);
	}

	[Fact]
	public async Task ExportBuilder_Should_ExposeRecipeNamesAndSources()
	{
		var member = await _roster.GetOrCreateMemberAsync("42", "anto");
		await _roster.ApplyUploadAsync(member, new UploadPayload([
			new UploadCharacter("Grimbart", "PALADIN", null, null, null, 60, [
				new UploadProfession("Alchimie", 295, 300, null, [new UploadRecipe(17635, "Flacon des Titans")]),
			]),
		]));
		await _roster.SetProfessionFromDiscordAsync("42", "anto", "Nayra", "Couture", 240, 300, null);

		var export = (await _modules.Export.BuildAsync()).Export;

		Assert.Equal(2, export.Characters.Count);
		Assert.Equal("Flacon des Titans", export.RecipeNames[17635]);
		var grimbart = export.Characters.Single(c => c.Name == "Grimbart");
		Assert.Equal("addon", grimbart.Professions.Single().Source);
		var nayra = export.Characters.Single(c => c.Name == "Nayra");
		Assert.Equal("discord", nayra.Professions.Single().Source);
	}

	[Fact]
	public async Task ApplyUpload_Should_RoundTripEquipmentToExport()
	{
		var member = await _roster.GetOrCreateMemberAsync("42", "anto");
		var payload = new UploadPayload([
			new UploadCharacter("Thorgal", "WARRIOR", null, null, null, 60, [],
				Equipment: new Dictionary<int, string> { [1] = "|Hitem:16963|h[Casque]|h", [16] = "|Hitem:19019|h[Épée]|h" }),
		]);

		await _roster.ApplyUploadAsync(member, payload);
		var export = (await _modules.Export.BuildAsync()).Export;

		var equipment = export.Characters.Single().Equipment!;
		Assert.Equal(2, equipment.Count);
		Assert.Equal("|Hitem:16963|h[Casque]|h", equipment[1]);
	}

	[Fact]
	public async Task LinkCharacter_Should_SetMainCharacterOnFirstLinkOnly()
	{
		await _roster.LinkCharacterAsync("42", "anto", "Asdubral Vect");
		await _roster.LinkCharacterAsync("42", "anto", "Sallymarow Vect");

		Assert.Equal("Asdubral Vect", await _roster.GetMainCharacterNameAsync("42"));
	}

	[Fact]
	public async Task SetMainCharacter_Should_SwitchMain_WhenCharacterLinkedToCaller_CaseInsensitive()
	{
		await _roster.LinkCharacterAsync("42", "anto", "Asdubral Vect");
		await _roster.LinkCharacterAsync("42", "anto", "Sallymarow Vect");

		var result = await _roster.SetMainCharacterAsync("42", "sallymarow vect");

		Assert.True(result.IsSuccess);
		Assert.Equal("Sallymarow Vect", await _roster.GetMainCharacterNameAsync("42"));
	}

	[Fact]
	public async Task SetMainCharacter_Should_Refuse_WhenCharacterUnknownOrLinkedToAnotherMember()
	{
		await _roster.LinkCharacterAsync("42", "anto", "Asdubral Vect");
		await _roster.LinkCharacterAsync("99", "autre", "Thorgal");

		var unknown = await _roster.SetMainCharacterAsync("42", "Inconnu");
		var foreign = await _roster.SetMainCharacterAsync("42", "Thorgal");

		Assert.False(unknown.IsSuccess);
		Assert.False(foreign.IsSuccess);
		Assert.Equal("Asdubral Vect", await _roster.GetMainCharacterNameAsync("42"));
	}

	[Fact]
	public async Task DeletingMainCharacter_Should_ClearMainCharacter()
	{
		await _roster.LinkCharacterAsync("42", "anto", "Asdubral Vect");
		_db.ChangeTracker.Clear();

		_db.Characters.Remove(await _db.Characters.SingleAsync());
		await _db.SaveChangesAsync();
		_db.ChangeTracker.Clear();

		Assert.Null((await _db.Members.SingleAsync()).MainCharacterId);
	}

	[Fact]
	public async Task GetNicknameTargets_Should_ListOnlyMembersWithMainCharacter()
	{
		await _roster.LinkCharacterAsync("42", "anto", "Asdubral Vect");
		await _roster.GetOrCreateMemberAsync("7", "sans-perso");

		var targets = await _roster.GetNicknameTargetsAsync();

		Assert.Equal([("42", "Asdubral Vect")], targets);
	}

	[Theory]
	[InlineData("Asdubral Vect", "Asdubral Vect")]
	[InlineData("  Asdubral   Vect ", "Asdubral Vect")]
	[InlineData("Unprénomtrèstrèslong Etunnomdefamilleinterminable", "Unprénomtrèstrèslong Etunnomdefa")]
	public void NicknameFor_Should_NormalizeAndCapAt32Characters(string characterName, string expected)
	{
		var nickname = GuildProfessions.Server.Discord.NicknameSync.For(characterName);

		Assert.Equal(expected, nickname);
		Assert.True(nickname.Length <= 32);
	}

	#region Helper Methods

	private static UploadPayload Payload(string characterName, params (string Name, int Level)[] professions)
	{
		return new UploadPayload([
			new UploadCharacter(characterName, null, null, null, null, null,
				professions.Select(p => new UploadProfession(p.Name, p.Level, 300, null, null)).ToList()),
		]);
	}

	#endregion
}
