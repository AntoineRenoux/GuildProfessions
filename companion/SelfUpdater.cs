using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace GuildProfessions.Companion;

public sealed record CompanionManifest(string Version, Dictionary<string, CompanionAsset> Assets, AddonAsset? Addon = null);

public sealed record CompanionAsset(string Url, string Sha256);

public sealed record AddonAsset(string Version, string Url, string Sha256);

/// <summary>Issue d'une recherche de mise à jour du compagnon.</summary>
public enum UpdateOutcome
{
	/// <summary>Déjà la dernière version publiée.</summary>
	UpToDate,
	/// <summary>Nouvelle version installée : le compagnon doit redémarrer.</summary>
	Installed,
	/// <summary>Recherche ou installation échouée (détail dans le journal).</summary>
	Failed,
	/// <summary>Lancé hors build publiée (dev) ou plateforme sans build : rien à faire.</summary>
	Unsupported,
	/// <summary>Une recherche est déjà en cours.</summary>
	Busy,
}

/// <summary>
/// Mise à jour automatique : compare la version embarquée au manifeste publié
/// par le serveur (GET /api/v1/companion/manifest), télécharge le zip de la
/// plateforme, vérifie son SHA-256, remplace l'exécutable puis redémarre.
/// config.json et l'état de synchro ne sont jamais touchés.
/// </summary>
public sealed class SelfUpdater(CompanionConfig config, string baseDirectory)
{
	private const string ExeBaseName = "GuildkeepCompanion";
	// Code de sortie qui demande à systemd (Restart=on-failure) de relancer le binaire neuf.
	private const int RestartExitCode = 75;

	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	public static Version CurrentVersion =>
		Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);

	/// <summary>Version affichée (menu, infobulle, journal) : « 1.0.42 ».</summary>
	public static string DisplayVersion => CurrentVersion.ToString(3);

	public static bool IsNewer(string candidate, Version current) =>
		Version.TryParse(candidate, out var parsed) && Normalize(parsed) > Normalize(current);

	// « 1.0.42 » et « 1.0.42.0 » sont la même version.
	private static Version Normalize(Version v) =>
		new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

	public static string? CurrentRid()
	{
		var arch = RuntimeInformation.ProcessArchitecture;
		if (OperatingSystem.IsWindows())
		{
			return arch == Architecture.X64 ? "win-x64" : null;
		}
		if (OperatingSystem.IsMacOS())
		{
			return arch == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
		}
		if (OperatingSystem.IsLinux())
		{
			return arch == Architecture.X64 ? "linux-x64" : null;
		}
		return null;
	}

	/// <summary>Le binaire tourne-t-il en exécutable publié (et pas via « dotnet x.dll » en dev) ?</summary>
	private static string? PublishedExePath()
	{
		var path = Environment.ProcessPath;
		return path is not null && Path.GetFileNameWithoutExtension(path) == ExeBaseName ? path : null;
	}

	public static void CleanupPreviousVersion()
	{
		var exePath = PublishedExePath();
		if (exePath is null)
		{
			return;
		}
		try
		{
			File.Delete(exePath + ".old");
		}
		catch
		{
			// Encore verrouillé : on retentera au prochain démarrage.
		}
	}

	/// <summary>true si une mise à jour a été installée (le process doit alors redémarrer).</summary>
	public async Task<bool> TryUpdateAsync(CancellationToken ct) =>
		await CheckAndInstallAsync(ct) == UpdateOutcome.Installed;

	/// <summary>Compare au manifeste publié et installe la nouvelle version s'il y en a une.</summary>
	public async Task<UpdateOutcome> CheckAndInstallAsync(CancellationToken ct)
	{
		var exePath = PublishedExePath();
		var rid = CurrentRid();
		if (exePath is null || rid is null)
		{
			return UpdateOutcome.Unsupported;
		}

		try
		{
			using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
			var manifestUrl = $"{config.ApiBaseUrl.TrimEnd('/')}/api/v1/companion/manifest";
			var manifest = await http.GetFromJsonAsync<CompanionManifest>(manifestUrl, JsonOptions, ct);
			if (manifest is null)
			{
				SyncService.Log("Vérification de mise à jour impossible : manifeste vide.");
				return UpdateOutcome.Failed;
			}
			if (!IsNewer(manifest.Version, CurrentVersion))
			{
				return UpdateOutcome.UpToDate;
			}
			if (!manifest.Assets.TryGetValue(rid, out var asset))
			{
				SyncService.Log($"Mise à jour {manifest.Version} disponible mais pas de build {rid}.");
				return UpdateOutcome.Failed;
			}

			SyncService.Log($"Mise à jour disponible : {CurrentVersion.ToString(3)} → {manifest.Version}. Téléchargement...");
			var zipBytes = await http.GetByteArrayAsync(asset.Url, ct);
			var hash = Convert.ToHexStringLower(SHA256.HashData(zipBytes));
			if (!string.Equals(hash, asset.Sha256, StringComparison.OrdinalIgnoreCase))
			{
				SyncService.Log("Mise à jour annulée : l'empreinte SHA-256 du téléchargement ne correspond pas.");
				return UpdateOutcome.Failed;
			}

			var newExePath = exePath + ".new";
			using (var zip = new ZipArchive(new MemoryStream(zipBytes)))
			{
				var entry = zip.Entries.FirstOrDefault(e =>
					Path.GetFileNameWithoutExtension(e.Name) == ExeBaseName && !e.Name.EndsWith(".pdb"));
				if (entry is null)
				{
					SyncService.Log("Mise à jour annulée : exécutable introuvable dans l'archive.");
					return UpdateOutcome.Failed;
				}
				entry.ExtractToFile(newExePath, overwrite: true);
			}
			if (!OperatingSystem.IsWindows())
			{
				File.SetUnixFileMode(newExePath,
					UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
					UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
					UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
			}

			// Un exécutable en fichier unique lit encore son propre fichier pour charger les
			// bibliothèques qu'il n'a pas utilisées (lancer un processus en demande plusieurs) :
			// une fois le fichier remplacé, elles seraient introuvables. On les charge d'abord.
			PrepareRestart();

			// Windows refuse d'écraser un exe en cours d'exécution mais accepte de
			// le renommer : on le met de côté (.old, supprimé au prochain démarrage).
			// Sous Linux/macOS, le nouveau fichier remplace l'ancien par un renommage.
			if (OperatingSystem.IsWindows())
			{
				File.Move(exePath, exePath + ".old", overwrite: true);
				try
				{
					File.Move(newExePath, exePath, overwrite: true);
				}
				catch
				{
					// Retour arrière : ne jamais laisser le dossier sans exécutable.
					File.Move(exePath + ".old", exePath, overwrite: true);
					throw;
				}
			}
			else
			{
				File.Move(newExePath, exePath, overwrite: true);
			}

			SyncService.Log($"Version {manifest.Version} installée, redémarrage.");
			return UpdateOutcome.Installed;
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			SyncService.Log($"Vérification de mise à jour impossible : {exception.Message}");
			return UpdateOutcome.Failed;
		}
	}

	/// <summary>
	/// Lance la nouvelle version puis quitte. Renvoie false (sans quitter) si le lancement
	/// échoue : le compagnon continue alors avec la version en cours.
	/// </summary>
	public bool Restart(string[] args)
	{
		// Sous systemd, on rend la main avec un code d'échec : le service relance le binaire neuf.
		if (Environment.GetEnvironmentVariable("INVOCATION_ID") is not null)
		{
			Environment.Exit(RestartExitCode);
		}
		try
		{
			var startInfo = new ProcessStartInfo(PublishedExePath()!)
			{
				UseShellExecute = false,
				WorkingDirectory = baseDirectory,
			};
			foreach (var arg in args)
			{
				startInfo.ArgumentList.Add(arg);
			}
			Process.Start(startInfo);
		}
		catch (Exception exception)
		{
			SyncService.Log($"Relance après mise à jour impossible : {exception.Message}");
			return false;
		}
		Environment.Exit(0);
		return true;
	}

	/// <summary>
	/// Lance un processus sans effet pour charger tout ce dont Process.Start a besoin,
	/// avant que le fichier de l'exécutable soit remplacé (macOS et Linux).
	/// </summary>
	public static void PrepareRestart()
	{
		if (OperatingSystem.IsWindows())
		{
			return; // l'ancien fichier, renommé, reste lisible
		}
		try
		{
			using var warmUp = Process.Start(new ProcessStartInfo("/usr/bin/true") { UseShellExecute = false });
			warmUp?.WaitForExit(5000);
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			// Sans /usr/bin/true : Restart retombera sur ses pieds si le lancement échoue.
		}
	}
}
