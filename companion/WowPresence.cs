using System.Text.Json;

namespace GuildProfessions.Companion;

/// <summary>Le jeu est-il vraiment installé dans ce dossier de branche ?</summary>
public static class WowInstall
{
	// Une désinstallation peut laisser Interface/ et WTF/ (réglages, addons) : seul le jeu fait foi.
	private static readonly string[] GameFiles = ["Wow.exe", "WowClassic.exe", "Wow-64.exe", "WowT.exe", "WowB.exe"];
	private const string MacGame = "World of Warcraft.app";

	public static bool HasGame(string? branchDir)
	{
		if (string.IsNullOrEmpty(branchDir) || !Directory.Exists(branchDir))
		{
			return false;
		}
		return Directory.Exists(Path.Combine(branchDir, MacGame)) ||
			GameFiles.Any(file => File.Exists(Path.Combine(branchDir, file)));
	}
}

public enum WowPresenceResult
{
	/// <summary>Le jeu est là où on l'attend.</summary>
	Installed,

	/// <summary>Le jeu a changé de dossier : le nouveau est donné.</summary>
	Moved,

	/// <summary>Le jeu est introuvable, mais le délai de grâce court encore.</summary>
	Missing,

	/// <summary>Introuvable depuis plus que le délai de grâce : le compagnon se désinstalle.</summary>
	Expired,
}

public sealed record WowPresenceCheck(WowPresenceResult Result, string? NewPath = null, DateTime? MissingSince = null, DateTime? Deadline = null);

/// <summary>
/// Suit la présence de WoW sur l'ordinateur. Introuvable partout (dossier
/// configuré et recherche automatique) pendant le délai de grâce d'affilée, le
/// jeu est considéré comme désinstallé. La date de la première absence est
/// gardée dans un fichier : un redémarrage ne remet pas le compteur à zéro, et
/// un seul retour du jeu (disque externe rebranché, réinstallation) l'efface.
/// </summary>
public sealed class WowPresence(string statePath, Func<string?, bool> hasGame, Func<string?> detect, Func<DateTime> utcNow, TimeSpan grace)
{
	public static readonly TimeSpan DefaultGrace = TimeSpan.FromDays(7);

	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	public WowPresenceCheck Check(string? wowPath)
	{
		if (hasGame(wowPath))
		{
			Clear();
			return new WowPresenceCheck(WowPresenceResult.Installed);
		}
		if (detect() is { } found && hasGame(found))
		{
			Clear();
			return new WowPresenceCheck(WowPresenceResult.Moved, NewPath: found);
		}
		var now = utcNow();
		var since = Load() ?? now;
		if (since > now)
		{
			since = now; // horloge reculée : on repart de maintenant
		}
		Save(since);
		var deadline = since + grace;
		return new WowPresenceCheck(now >= deadline ? WowPresenceResult.Expired : WowPresenceResult.Missing,
			MissingSince: since, Deadline: deadline);
	}

	private DateTime? Load()
	{
		try
		{
			if (!File.Exists(statePath))
			{
				return null;
			}
			return JsonSerializer.Deserialize<State>(File.ReadAllText(statePath), JsonOptions)?.MissingSinceUtc;
		}
		catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
		{
			return null; // illisible : le délai repart de maintenant (jamais plus tôt que prévu)
		}
	}

	private void Save(DateTime since)
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
			File.WriteAllText(statePath, JsonSerializer.Serialize(new State(since), JsonOptions));
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// Non gardé : le délai repartira au prochain démarrage, jamais plus tôt.
		}
	}

	private void Clear()
	{
		try
		{
			File.Delete(statePath);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
		}
	}

	private sealed record State(DateTime MissingSinceUtc);
}
