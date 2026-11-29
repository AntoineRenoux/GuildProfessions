using System.Diagnostics;

namespace GuildProfessions.Companion;

/// <summary>
/// Désinstallation complète du compagnon, quand WoW a disparu de l'ordinateur :
/// lancement à l'ouverture de session, données (guildes, journal, état),
/// restes de l'addon dans l'ancien dossier du jeu, puis le pack lui-même
/// (exécutable ou Guildkeep.app, config.json…). Seuls des fichiers connus du
/// compagnon sont supprimés : un dossier n'est retiré que s'il ne contient
/// plus rien d'autre.
/// </summary>
public static class SelfUninstaller
{
	/// <summary>Fichiers du pack, à côté de l'exécutable ou de Guildkeep.app.</summary>
	private static readonly string[] PackFiles =
	[
		"GuildkeepCompanion", "GuildkeepCompanion.exe", "GuildkeepCompanion.old", "GuildkeepCompanion.exe.old",
		"config.json", "companion-state.json", "LISEZMOI-README.txt",
	];

	private const string MacApp = "Guildkeep.app";

	/// <summary>Ce qui sera retiré du dossier du pack (fichiers et app présents).</summary>
	public static List<string> PackEntries(string packDirectory)
	{
		var entries = PackFiles.Select(name => Path.Combine(packDirectory, name)).Where(File.Exists).ToList();
		var app = Path.Combine(packDirectory, MacApp);
		if (Directory.Exists(app))
		{
			entries.Add(app);
		}
		return entries;
	}

	/// <summary>Restes de l'addon dans l'ancien dossier du jeu : le dossier de l'addon et ses données enregistrées.</summary>
	public static List<string> AddonLeftovers(string? wowPath)
	{
		var leftovers = new List<string>();
		if (string.IsNullOrEmpty(wowPath) || !Directory.Exists(wowPath))
		{
			return leftovers;
		}
		var addon = Path.Combine(wowPath, "Interface", "AddOns", AddonInstaller.AddonFolder);
		if (Directory.Exists(addon))
		{
			leftovers.Add(addon);
		}
		var accounts = Path.Combine(wowPath, "WTF", "Account");
		if (Directory.Exists(accounts))
		{
			foreach (var account in Directory.EnumerateDirectories(accounts))
			{
				foreach (var name in new[] { "Guildkeep.lua", "Guildkeep.lua.bak" })
				{
					var file = Path.Combine(account, "SavedVariables", name);
					if (File.Exists(file))
					{
						leftovers.Add(file);
					}
				}
			}
		}
		return leftovers;
	}

	public static void Uninstall(string packDirectory, string dataDirectory, string? wowPath, Action? removeAutoStart = null)
	{
		SyncService.Log("World of Warcraft n'est plus sur cet ordinateur : désinstallation de Guildkeep.");
		(removeAutoStart ?? (() => AutoStart.Sync(false)))();

		foreach (var leftover in AddonLeftovers(wowPath))
		{
			Delete(leftover);
		}
		Delete(dataDirectory);

		var entries = PackEntries(packDirectory);
		if (OperatingSystem.IsWindows())
		{
			// Windows refuse de supprimer un exécutable en cours : un cmd caché s'en charge
			// juste après l'arrêt du compagnon.
			ScheduleWindowsDeletion(entries, packDirectory);
			return;
		}
		foreach (var entry in entries)
		{
			Delete(entry);
		}
		RemoveIfEmpty(packDirectory);
	}

	private static void Delete(string path)
	{
		try
		{
			if (Directory.Exists(path))
			{
				Directory.Delete(path, recursive: true);
			}
			else if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// Rien à journaliser : le journal est en train de disparaître.
		}
	}

	private static void RemoveIfEmpty(string directory)
	{
		try
		{
			if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
			{
				Directory.Delete(directory);
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
		}
	}

	/// <summary>Commande cmd qui attend l'arrêt du compagnon puis supprime le pack (dossier retiré seulement s'il est vide).</summary>
	public static string WindowsDeletionCommand(IEnumerable<string> entries, string packDirectory)
	{
		var steps = entries.Select(entry => Directory.Exists(entry)
			? $"rmdir /s /q \"{entry}\""
			: $"del /f /q \"{entry}\"");
		return "/c timeout /t 3 /nobreak >nul & " + string.Join(" & ", steps) + $" & rmdir \"{packDirectory}\"";
	}

	private static void ScheduleWindowsDeletion(List<string> entries, string packDirectory)
	{
		try
		{
			Process.Start(new ProcessStartInfo("cmd.exe", WindowsDeletionCommand(entries, packDirectory))
			{
				CreateNoWindow = true,
				UseShellExecute = false,
				WindowStyle = ProcessWindowStyle.Hidden,
			});
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
		}
	}
}
