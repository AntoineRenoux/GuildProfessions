using System.Text.Json;

namespace GuildProfessions.Companion;

/// <summary>
/// Le compagnon sans son interface : préparation (configuration, guilde du
/// pack, instance unique, WoW, addon), puis veille et synchro. Utilisé par
/// l'icône de notification comme par le mode console (--console, ou Linux
/// sans bureau).
/// </summary>
public sealed class CompanionEngine(string[] args) : IDisposable
{
	private SyncService? _sync;
	private SelfUpdater? _updater;
	private AddonInstaller? _addonInstaller;
	private IDisposable? _instanceLock;
	private string? _configPath;
	private string? _packDirectory;
	private WowPresence? _presence;

	/// <summary>Toutes les combien on vérifie que le jeu est toujours installé.</summary>
	public static readonly TimeSpan PresenceEvery = TimeSpan.FromHours(1);

	public bool Background { get; } = args.Contains("--background");

	public CompanionConfig Config { get; private set; } = new();

	/// <summary>
	/// Dossier de config.json : à côté de l'exécutable, ou à côté de l'app sur
	/// macOS (Guildkeep.app/Contents/MacOS → le dossier qui contient l'app), là où
	/// le serveur place la configuration de la guilde dans le pack.
	/// </summary>
	public static string ConfigDirectory(string baseDirectory)
	{
		var dir = baseDirectory.TrimEnd('/', '\\');
		var marker = ".app" + Path.DirectorySeparatorChar + "Contents" + Path.DirectorySeparatorChar + "MacOS";
		var index = dir.LastIndexOf(marker, StringComparison.Ordinal);
		if (index < 0 || index + marker.Length != dir.Length)
		{
			return dir;
		}
		var appBundle = dir[..(index + ".app".Length)];
		return Path.GetDirectoryName(appBundle) ?? dir;
	}

	/// <summary>Prépare le compagnon ; renvoie un code de sortie s'il doit s'arrêter là (déjà lancé).</summary>
	public async Task<int?> PrepareAsync()
	{
		var baseDirectory = ConfigDirectory(AppContext.BaseDirectory);
		_packDirectory = baseDirectory;
		_configPath = Path.Combine(baseDirectory, "config.json");

		SyncService.Log($"Guildkeep Companion v{SelfUpdater.DisplayVersion} : le pont entre ta guilde et l'addon.");
		SelfUpdater.CleanupPreviousVersion();
		Config = CompanionConfig.LoadOrCreate(_configPath);

		_updater = new SelfUpdater(Config, baseDirectory);
		// Lancé à la main (pack de la guilde) : à jour tout de suite, le joueur va jouer.
		if (!Background && Config.AutoUpdate && await _updater.TryUpdateAsync(CancellationToken.None))
		{
			RestartNow();
		}

		// La guilde de ce pack rejoint la liste des guildes du poste (un pack par guilde, un seul compagnon).
		var guildStore = GuildStore.Default();
		if (!string.IsNullOrEmpty(Config.GuildToken) && guildStore.AddOrUpdate(new GuildEntry
		{
			Name = Config.GuildName,
			Token = Config.GuildToken,
			ApiBaseUrl = Config.ApiBaseUrl,
			UploadToken = Config.UploadToken,
		}))
		{
			SyncService.Log($"Guilde « {(Config.GuildName.Length > 0 ? Config.GuildName : "du pack")} » ajoutée à ce poste.");
		}
		if (guildStore.Load().Count == 0)
		{
			SyncService.Log("Aucune guilde : télécharge le pack depuis le lien de ta guilde (donné par son administrateur) et lance-le.");
			CompanionStatus.Shared.Fail("aucune guilde, lance le pack téléchargé depuis le lien de ta guilde");
		}

		// Un seul compagnon par poste : s'il tourne déjà, il lira la guilde ajoutée ci-dessus.
		_instanceLock = SingleInstance.TryAcquire(GuildStore.DefaultDirectory, TimeSpan.FromSeconds(10));
		if (_instanceLock is null)
		{
			SyncService.Log("Le compagnon tourne déjà sur ce poste : il synchronise maintenant cette guilde aussi.");
			return 0;
		}

		if (string.IsNullOrEmpty(Config.WowPath) && WowLocator.Detect() is { } detected)
		{
			Config.WowPath = detected.Path;
			SyncService.Log($"WoW détecté via {detected.Source} : {detected.Path}");
		}

		AutoStart.Sync(Config.AutoStart);

		_addonInstaller = Config.InstallAddon ? new AddonInstaller(Config) : null;
		if (WowFound && _addonInstaller is not null && !Background)
		{
			await _addonInstaller.EnsureLatestAsync(CancellationToken.None);
		}
		_sync = new SyncService(Config, guildStore, baseDirectory);
		_presence = new WowPresence(Path.Combine(GuildStore.DefaultDirectory, "wow-absence.json"), WowInstall.HasGame,
			() => WowLocator.Detect()?.Path, () => DateTime.UtcNow, WowPresence.DefaultGrace);
		return null;
	}

	private bool WowFound => !string.IsNullOrEmpty(Config.WowPath) && Directory.Exists(Config.WowPath);

	/// <summary>
	/// Veille et synchro jusqu'à l'arrêt demandé, en vérifiant toutes les heures
	/// que le jeu est toujours installé. Renvoie true si le compagnon s'est
	/// désinstallé (WoW introuvable depuis plus de 7 jours) : il faut alors s'arrêter.
	/// </summary>
	public async Task<bool> RunAsync(CancellationToken ct)
	{
		if (_sync is null || _presence is null)
		{
			throw new InvalidOperationException("PrepareAsync d'abord.");
		}
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
		var gameReady = WowInstall.HasGame(Config.WowPath);
		var sync = gameReady
			? _sync.RunAsync(() => WowProcess.IsRunning(Config.WowPath), OnWakeAsync, stop.Token)
			: Task.Delay(Timeout.Infinite, stop.Token);
		var presence = WatchPresenceAsync(gameReady, stop.Token);
		var first = await Task.WhenAny(sync, presence);
		var uninstall = first == presence && presence.IsCompletedSuccessfully && presence.Result;
		stop.Cancel();
		try
		{
			await Task.WhenAll(sync, presence);
		}
		catch (OperationCanceledException)
		{
		}
		if (uninstall)
		{
			Uninstall();
			return true;
		}
		ct.ThrowIfCancellationRequested();
		return false;
	}

	/// <summary>Présence du jeu, à l'heure : retour, changement de dossier, absence prolongée.</summary>
	private async Task<bool> WatchPresenceAsync(bool gameReady, CancellationToken ct)
	{
		var missing = !gameReady;
		var reported = false;
		using var timer = new PeriodicTimer(PresenceEvery);
		do
		{
			var check = _presence!.Check(Config.WowPath);
			switch (check.Result)
			{
				case WowPresenceResult.Installed when missing:
					SyncService.Log("World of Warcraft est de nouveau là : reprise de la synchronisation.");
					RestartNow();
					break;
				case WowPresenceResult.Moved:
					var moved = SaveWowPath(check.NewPath!);
					SyncService.Log($"World of Warcraft a changé de dossier : {check.NewPath}");
					if (moved)
					{
						RestartNow();
					}
					break;
				case WowPresenceResult.Missing:
					missing = true;
					var since = check.MissingSince!.Value.ToLocalTime();
					var deadline = check.Deadline!.Value.ToLocalTime();
					if (!reported)
					{
						reported = true;
						SyncService.Log($"World of Warcraft introuvable depuis le {since:dd/MM à HH:mm} : sans retour du jeu, " +
							$"Guildkeep se désinstallera le {deadline:dd/MM à HH:mm}. Renseigne wowPath dans config.json s'il est ailleurs.");
					}
					CompanionStatus.Shared.Fail($"World of Warcraft introuvable depuis le {since:dd/MM}, Guildkeep se désinstallera le {deadline:dd/MM}");
					break;
				case WowPresenceResult.Expired:
					return true;
			}
		}
		while (await timer.WaitForNextTickAsync(ct));
		return false;
	}

	// Le verrou d'instance est rendu d'abord : le compagnon relancé ne doit pas se croire en double.
	// Si la relance échoue, on reprend le verrou et on continue avec la version en cours.
	private void RestartNow()
	{
		var hadLock = _instanceLock is not null;
		_instanceLock?.Dispose();
		_instanceLock = null;
		if (_updater?.Restart(args) == false)
		{
			if (hadLock)
			{
				_instanceLock = SingleInstance.TryAcquire(GuildStore.DefaultDirectory, TimeSpan.FromSeconds(5));
			}
			SyncService.Log("Relance impossible : le compagnon continue avec la version en cours, la nouvelle prendra effet au prochain démarrage.");
		}
	}

	private bool SaveWowPath(string path)
	{
		Config.WowPath = path;
		if (_configPath is null)
		{
			return false;
		}
		try
		{
			Config.Save(_configPath);
			return true;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			SyncService.Log($"Nouveau dossier de WoW non enregistré dans config.json : {exception.Message}");
			return false;
		}
	}

	private void Uninstall()
	{
		var wowPath = Config.WowPath;
		_sync?.Dispose();
		_sync = null;
		_instanceLock?.Dispose();
		_instanceLock = null;
		SelfUninstaller.Uninstall(_packDirectory ?? ConfigDirectory(AppContext.BaseDirectory), GuildStore.DefaultDirectory, wowPath);
		// Plus rien ne doit réécrire dans le dossier de données qui vient d'être supprimé.
		CompanionLog.Enabled = false;
	}

	// Au réveil (WoW lancé) : addon et compagnon mis à jour si besoin, puis synchro.
	private async Task OnWakeAsync(CancellationToken ct)
	{
		await _updateGate.WaitAsync(ct);
		try
		{
			if (_addonInstaller is not null)
			{
				await _addonInstaller.EnsureLatestAsync(ct);
			}
			if (Config.AutoUpdate && _updater is not null && await _updater.TryUpdateAsync(ct))
			{
				RestartNow();
			}
		}
		finally
		{
			_updateGate.Release();
		}
	}

	// Une seule recherche de mise à jour à la fois (réveil de WoW ou bouton du menu).
	private readonly SemaphoreSlim _updateGate = new(1, 1);

	/// <summary>
	/// « Rechercher des mises à jour » du menu : addon puis compagnon, même si la mise
	/// à jour automatique est coupée dans config.json (le joueur l'a demandé).
	/// </summary>
	public async Task<UpdateOutcome> CheckForUpdatesAsync(CancellationToken ct)
	{
		if (!await _updateGate.WaitAsync(0, ct))
		{
			return UpdateOutcome.Busy;
		}
		try
		{
			SyncService.Log("Recherche de mises à jour demandée depuis l'icône.");
			if (_addonInstaller is not null)
			{
				await _addonInstaller.EnsureLatestAsync(ct);
			}
			var outcome = _updater is null ? UpdateOutcome.Unsupported : await _updater.CheckAndInstallAsync(ct);
			SyncService.Log(outcome switch
			{
				UpdateOutcome.UpToDate => $"Compagnon à jour (v{SelfUpdater.DisplayVersion}).",
				UpdateOutcome.Unsupported => "Mise à jour du compagnon indisponible pour cette installation (build non publiée ou plateforme sans build).",
				UpdateOutcome.Failed => "Mise à jour du compagnon non installée : voir les lignes précédentes.",
				_ => "Nouvelle version du compagnon installée.",
			});
			if (outcome == UpdateOutcome.Installed)
			{
				RestartNow();
			}
			return outcome;
		}
		finally
		{
			_updateGate.Release();
		}
	}

	/// <summary>Guildes du poste (menu de l'icône : une connexion Discord par guilde).</summary>
	public IReadOnlyList<GuildEntry> Guilds => GuildStore.Default().Load();

	private int _loginRunning;

	/// <summary>
	/// « Se connecter avec Discord » pour une guilde : navigateur ouvert, token
	/// personnel reçu et rangé, puis synchro pour que l'envoi parte déjà à ton nom.
	/// </summary>
	public async Task LoginWithDiscordAsync(GuildEntry guild, CancellationToken ct)
	{
		if (Interlocked.Exchange(ref _loginRunning, 1) == 1)
		{
			SyncService.Log("Une connexion Discord est déjà en cours : termine-la dans ton navigateur.");
			return;
		}
		try
		{
			var result = await new DiscordLogin(GuildStore.Default(), Config.ApiBaseUrl).RunAsync(guild, DiscordLogin.OpenInBrowser, ct);
			SyncService.Log(DiscordLogin.Describe(result, guild.Name));
			if (result.Outcome == DiscordLogin.Outcome.Connected)
			{
				await SyncNowAsync(ct);
			}
			CompanionStatus.Shared.Touch();
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			SyncService.Log($"Connexion Discord impossible : {exception.Message}");
		}
		finally
		{
			Interlocked.Exchange(ref _loginRunning, 0);
		}
	}

	/// <summary>
	/// « Signaler un bug » depuis le menu de l'icône : le texte du joueur et le
	/// journal du compagnon (7 derniers jours s'il est long), à la première guilde du poste.
	/// </summary>
	public async Task<BugReportResult> ReportBugAsync(string description, CancellationToken ct)
	{
		if (BugReports.GuildFor(Guilds, null) is not { } guild)
		{
			return BugReportResult.NoGuild;
		}
		if (description.Trim().Length == 0)
		{
			return BugReportResult.Empty;
		}
		SyncService.Log("Ticket « Signaler un bug » en cours d'envoi.");
		BugReportResult result;
		try
		{
			using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
			var apiBase = new Uri((guild.ApiBaseUrl.Length > 0 ? guild.ApiBaseUrl : Config.ApiBaseUrl).TrimEnd('/') + "/");
			result = await BugReports.SendAsync(http, apiBase, guild, BugReports.FromCompanion(description, guild, DateTime.Now), ct);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			SyncService.Log($"Ticket non envoyé : {exception.Message}");
			return BugReportResult.Failed;
		}
		SyncService.Log($"Ticket : {BugReports.Describe(result)}");
		return result;
	}

	public Task SyncNowAsync(CancellationToken ct) =>
		_sync is null || !WowFound ? Task.CompletedTask : _sync.SyncNowAsync(ct);

	/// <summary>Choix du menu : lancement à l'ouverture de session, gardé dans config.json.</summary>
	public void SetAutoStart(bool enabled)
	{
		Config.AutoStart = enabled;
		AutoStart.Sync(enabled);
		if (_configPath is not null)
		{
			try
			{
				Config.Save(_configPath);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				SyncService.Log($"Choix non enregistré dans config.json : {exception.Message}");
			}
		}
	}

	public void Dispose()
	{
		_sync?.Dispose();
		_instanceLock?.Dispose();
	}
}
