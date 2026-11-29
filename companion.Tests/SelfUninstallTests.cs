using GuildProfessions.Companion;
using Xunit;

namespace GuildProfessions.Companion.Tests;

/// <summary>WoW désinstallé : le compagnon attend 7 jours d'absence, puis se désinstalle sans toucher à autre chose.</summary>
public sealed class SelfUninstallTests : IDisposable
{
	private readonly string _root = Directory.CreateTempSubdirectory("gk-uninstall-").FullName;

	public SelfUninstallTests()
	{
		// Le journal des essais reste dans le dossier temporaire, jamais dans celui du joueur.
		CompanionLog.Directory = Path.Combine(_root, "log");
	}

	public void Dispose() => Directory.Delete(_root, recursive: true);

	private string Make(params string[] relative)
	{
		var path = Path.Combine([_root, .. relative]);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, "x");
		return path;
	}

	private WowPresence Presence(string? detected, Func<DateTime> now, Func<string?, bool>? hasGame = null) =>
		new(Path.Combine(_root, "data", "wow-absence.json"), hasGame ?? WowInstall.HasGame, () => detected, now, TimeSpan.FromDays(7));

	[Fact]
	public void HasGame_Should_RequireTheGameItself_NotLeftoverFolders()
	{
		var branch = Path.Combine(_root, "_forever_");
		Directory.CreateDirectory(Path.Combine(branch, "Interface"));
		Directory.CreateDirectory(Path.Combine(branch, "WTF"));
		Assert.False(WowInstall.HasGame(branch), "Interface et WTF restent souvent après une désinstallation");

		Directory.CreateDirectory(Path.Combine(branch, "World of Warcraft.app"));
		Assert.True(WowInstall.HasGame(branch));

		var windows = Path.Combine(_root, "win", "_forever_");
		Make("win", "_forever_", "Wow.exe");
		Assert.True(WowInstall.HasGame(windows));
		Assert.False(WowInstall.HasGame(null));
		Assert.False(WowInstall.HasGame(Path.Combine(_root, "absent")));
	}

	[Fact]
	public void Presence_Should_WaitSevenDays_AcrossRestarts_BeforeExpiring()
	{
		var now = new DateTime(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc);
		var first = Presence(null, () => now).Check("/nulle/part");
		Assert.Equal(WowPresenceResult.Missing, first.Result);
		Assert.Equal(now, first.MissingSince);
		Assert.Equal(now.AddDays(7), first.Deadline);

		// Un redémarrage de l'ordinateur ne remet pas le compteur à zéro.
		now = now.AddDays(6);
		var later = Presence(null, () => now).Check("/nulle/part");
		Assert.Equal(WowPresenceResult.Missing, later.Result);
		Assert.Equal(first.MissingSince, later.MissingSince);

		now = now.AddDays(1);
		Assert.Equal(WowPresenceResult.Expired, Presence(null, () => now).Check("/nulle/part").Result);
	}

	[Fact]
	public void Presence_Should_ResetWhenTheGameComesBack()
	{
		var now = new DateTime(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc);
		var installed = false;
		Assert.Equal(WowPresenceResult.Missing, Presence(null, () => now, _ => installed).Check("/jeu").Result);

		// Disque externe rebranché : le jeu revient, l'absence est oubliée.
		installed = true;
		now = now.AddDays(5);
		Assert.Equal(WowPresenceResult.Installed, Presence(null, () => now, _ => installed).Check("/jeu").Result);

		installed = false;
		now = now.AddDays(5);
		var again = Presence(null, () => now, _ => installed).Check("/jeu");
		Assert.Equal(WowPresenceResult.Missing, again.Result);
		Assert.Equal(now, again.MissingSince);
	}

	[Fact]
	public void Presence_Should_FollowAGameThatMoved()
	{
		var now = DateTime.UtcNow;
		var check = Presence("/nouveau/_forever_", () => now, path => path == "/nouveau/_forever_").Check("/ancien/_forever_");
		Assert.Equal(WowPresenceResult.Moved, check.Result);
		Assert.Equal("/nouveau/_forever_", check.NewPath);

		// Un dossier détecté mais sans le jeu (restes d'une désinstallation) ne compte pas.
		var leftovers = Presence("/restes/_forever_", () => now, _ => false).Check("/ancien/_forever_");
		Assert.Equal(WowPresenceResult.Missing, leftovers.Result);
	}

	[Fact]
	public void Presence_Should_NeverExpireEarly_OnAnUnreadableFile()
	{
		var now = new DateTime(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc);
		Make("data", "wow-absence.json");
		File.WriteAllText(Path.Combine(_root, "data", "wow-absence.json"), "{ abîmé");
		var check = Presence(null, () => now).Check("/nulle/part");
		Assert.Equal(WowPresenceResult.Missing, check.Result);
		Assert.Equal(now, check.MissingSince);
	}

	[Fact]
	public void Uninstall_Should_RemoveOnlyGuildkeepFiles()
	{
		var pack = Path.Combine(_root, "Downloads", "Guildkeep");
		Make("Downloads", "Guildkeep", "Guildkeep.app", "Contents", "MacOS", "GuildkeepCompanion");
		Make("Downloads", "Guildkeep", "config.json");
		Make("Downloads", "Guildkeep", "companion-state.json");
		Make("Downloads", "Guildkeep", "LISEZMOI-README.txt");
		var data = Path.Combine(_root, "data");
		Make("data", "guildes.json");
		Make("data", "companion.log");
		var wow = Path.Combine(_root, "_forever_");
		Make("_forever_", "Interface", "AddOns", "Guildkeep", "Guildkeep.toc");
		Make("_forever_", "Interface", "AddOns", "AutreAddon", "AutreAddon.toc");
		Make("_forever_", "WTF", "Account", "COMPTE", "SavedVariables", "Guildkeep.lua");
		Make("_forever_", "WTF", "Account", "COMPTE", "SavedVariables", "Guildkeep.lua.bak");
		Make("_forever_", "WTF", "Account", "COMPTE", "SavedVariables", "AutreAddon.lua");
		var autoStartRemoved = false;

		SelfUninstaller.Uninstall(pack, data, wow, () => autoStartRemoved = true);

		Assert.True(autoStartRemoved, "lancement à l'ouverture de session retiré");
		Assert.False(Directory.Exists(pack), "pack vidé de ses fichiers, puis retiré");
		Assert.False(Directory.Exists(data), "données du compagnon supprimées");
		Assert.False(Directory.Exists(Path.Combine(wow, "Interface", "AddOns", "Guildkeep")), "addon retiré");
		Assert.False(File.Exists(Path.Combine(wow, "WTF", "Account", "COMPTE", "SavedVariables", "Guildkeep.lua")));
		Assert.True(File.Exists(Path.Combine(wow, "Interface", "AddOns", "AutreAddon", "AutreAddon.toc")), "autre addon intact");
		Assert.True(File.Exists(Path.Combine(wow, "WTF", "Account", "COMPTE", "SavedVariables", "AutreAddon.lua")), "autres données intactes");
	}

	[Fact]
	public void Uninstall_Should_KeepThePackFolder_WhenItHoldsOtherFiles()
	{
		var pack = Path.Combine(_root, "Downloads");
		Make("Downloads", "GuildkeepCompanion");
		Make("Downloads", "config.json");
		var personal = Make("Downloads", "facture.pdf");

		SelfUninstaller.Uninstall(pack, Path.Combine(_root, "data"), null, () => { });

		Assert.True(File.Exists(personal), "un fichier qui n'est pas au compagnon n'est jamais touché");
		Assert.False(File.Exists(Path.Combine(pack, "GuildkeepCompanion")));
		Assert.False(File.Exists(Path.Combine(pack, "config.json")));
	}

	[Fact]
	public void WindowsCommand_Should_WaitThenDeleteTheKnownFiles()
	{
		var command = SelfUninstaller.WindowsDeletionCommand([@"C:\Users\a\Downloads\Guildkeep\GuildkeepCompanion.exe", @"C:\Users\a\Downloads\Guildkeep\config.json"],
			@"C:\Users\a\Downloads\Guildkeep");
		Assert.StartsWith("/c timeout /t 3 /nobreak >nul & ", command);
		Assert.Contains(@"del /f /q ""C:\Users\a\Downloads\Guildkeep\GuildkeepCompanion.exe""", command);
		Assert.EndsWith(@"rmdir ""C:\Users\a\Downloads\Guildkeep""", command);
		Assert.DoesNotContain("/s /q \"C:\\Users\\a\\Downloads\\Guildkeep\"", command);
	}
}
