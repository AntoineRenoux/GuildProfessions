using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace GuildProfessions.Companion;

/// <summary>
/// Le compagnon côté joueur : une icône dans la zone de notification (Windows),
/// la barre des menus (macOS) ou la barre système (Linux), sans fenêtre ni
/// console. Son menu montre l'état (veille, synchro active, problème à régler)
/// et offre : synchroniser maintenant, ouvrir le journal, signaler un bug,
/// lancement à l'ouverture de session, quitter.
/// </summary>
public sealed class TrayApp(CompanionEngine engine) : Application
{
	private readonly CancellationTokenSource _stop = new();
	private TrayIcon? _tray;
	private NativeMenuItem? _status;
	private NativeMenuItem? _autoStart;
	private NativeMenu? _menu;
	private readonly List<NativeMenuItem> _discordItems = [];
	private BugReportWindow? _bugWindow;

	// Thème des contrôles : sans lui, la fenêtre « Signaler un bug » n'afficherait ni champ ni bouton.
	public override void Initialize() => Styles.Add(new FluentTheme());

	public override void OnFrameworkInitializationCompleted()
	{
		if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
		{
			desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
			BuildTray(desktop);
			_ = Task.Run(() => RunEngineAsync(desktop));
		}
		base.OnFrameworkInitializationCompleted();
	}

	private void BuildTray(IClassicDesktopStyleApplicationLifetime desktop)
	{
		_status = new NativeMenuItem { Header = CompanionStatus.Shared.Summary(), IsEnabled = false };
		var syncNow = new NativeMenuItem { Header = "Synchroniser maintenant" };
		syncNow.Click += (_, _) => _ = Task.Run(() => engine.SyncNowAsync(_stop.Token));
		var checkUpdates = new NativeMenuItem { Header = CheckUpdatesLabel };
		checkUpdates.Click += (_, _) => _ = CheckForUpdatesAsync(checkUpdates);
		var openLog = new NativeMenuItem { Header = "Ouvrir le journal" };
		openLog.Click += (_, _) => Open(CompanionLog.FilePath);
		var reportBug = new NativeMenuItem { Header = "Signaler un bug…" };
		reportBug.Click += (_, _) => ShowBugReport();
		_autoStart = new NativeMenuItem
		{
			Header = "Lancer à l'ouverture de session",
			ToggleType = MenuItemToggleType.CheckBox,
			IsChecked = engine.Config.AutoStart,
		};
		_autoStart.Click += (_, _) =>
		{
			engine.SetAutoStart(!engine.Config.AutoStart);
			_autoStart.IsChecked = engine.Config.AutoStart;
		};
		var quit = new NativeMenuItem { Header = "Quitter Guildkeep" };
		quit.Click += async (_, _) => await QuitAsync(desktop);

		var version = new NativeMenuItem { Header = $"Guildkeep compagnon v{SelfUpdater.DisplayVersion}", IsEnabled = false };

		var menu = new NativeMenu();
		_menu = menu;
		menu.Items.Add(version);
		menu.Items.Add(_status);
		menu.Items.Add(new NativeMenuItemSeparator());
		menu.Items.Add(syncNow);
		menu.Items.Add(checkUpdates);
		menu.Items.Add(openLog);
		menu.Items.Add(reportBug);
		menu.Items.Add(_autoStart);
		menu.Items.Add(new NativeMenuItemSeparator());
		menu.Items.Add(quit);

		_tray = new TrayIcon
		{
			Icon = LoadIcon(),
			ToolTipText = CompanionStatus.Shared.ToolTip(),
			Menu = menu,
			IsVisible = true,
		};
		TrayIcon.SetIcons(this, [_tray]);
		RefreshDiscordItems();
		CompanionStatus.Shared.Changed += () => Dispatcher.UIThread.Post(Refresh);
	}

	/// <summary>
	/// Une ligne par guilde, sous l'état : « Se connecter avec Discord » tant que
	/// le compagnon n'est pas relié au compte du joueur, puis le compte relié.
	/// </summary>
	private void RefreshDiscordItems()
	{
		if (_menu is null)
		{
			return;
		}
		foreach (var item in _discordItems)
		{
			_menu.Items.Remove(item);
		}
		_discordItems.Clear();
		var guilds = engine.Guilds;
		foreach (var guild in guilds)
		{
			var suffix = guilds.Count > 1 && guild.Name.Length > 0 ? $" · {guild.Name}" : "";
			NativeMenuItem item;
			if (guild.UploadToken.Length > 0)
			{
				var who = guild.DiscordName.Length > 0 ? guild.DiscordName : "ton compte";
				item = new NativeMenuItem { Header = $"Connecté à Discord : {who}{suffix}", IsEnabled = false };
			}
			else
			{
				item = new NativeMenuItem { Header = $"Se connecter avec Discord{suffix}" };
				var target = guild;
				item.Click += (_, _) => _ = Task.Run(() => engine.LoginWithDiscordAsync(target, _stop.Token));
			}
			_discordItems.Add(item);
		}
		// Juste après l'état et son séparateur.
		var first = _menu.Items.IndexOf(_status!) + 2;
		for (var i = 0; i < _discordItems.Count; i++)
		{
			_menu.Items.Insert(first + i, _discordItems[i]);
		}
	}

	/// <summary>Une seule fenêtre « Signaler un bug » à la fois : un second clic la ramène devant.</summary>
	private void ShowBugReport()
	{
		if (_bugWindow is not null)
		{
			_bugWindow.Activate();
			return;
		}
		_bugWindow = new BugReportWindow(engine.ReportBugAsync, LoadIcon());
		_bugWindow.Closed += (_, _) => _bugWindow = null;
		_bugWindow.Show();
		_bugWindow.Activate();
	}

	private const string CheckUpdatesLabel = "Rechercher des mises à jour";

	/// <summary>
	/// Bouton du menu : le libellé suit la recherche (en cours, puis son issue) et
	/// revient à la normale quelques secondes après. Le détail est dans le journal.
	/// </summary>
	private async Task CheckForUpdatesAsync(NativeMenuItem item)
	{
		void Show(string header, bool enabled) => Dispatcher.UIThread.Post(() =>
		{
			item.Header = header;
			item.IsEnabled = enabled;
		});

		Show("Recherche des mises à jour…", false);
		UpdateOutcome outcome;
		try
		{
			outcome = await Task.Run(() => engine.CheckForUpdatesAsync(_stop.Token));
		}
		catch (OperationCanceledException)
		{
			return;
		}
		catch (Exception exception)
		{
			SyncService.Log($"Recherche de mises à jour impossible : {exception.Message}");
			outcome = UpdateOutcome.Failed;
		}
		Show(UpdateOutcomeLabel(outcome), false);
		if (outcome == UpdateOutcome.Installed)
		{
			return;
		}
		try
		{
			await Task.Delay(TimeSpan.FromSeconds(8), _stop.Token);
		}
		catch (OperationCanceledException)
		{
			return;
		}
		Show(CheckUpdatesLabel, true);
	}

	public static string UpdateOutcomeLabel(UpdateOutcome outcome) => outcome switch
	{
		UpdateOutcome.UpToDate => $"Déjà à jour (v{SelfUpdater.DisplayVersion})",
		UpdateOutcome.Installed => "Mise à jour installée, redémarrage…",
		UpdateOutcome.Unsupported => "Mise à jour indisponible pour cette installation",
		UpdateOutcome.Busy => "Recherche déjà en cours…",
		_ => "Recherche impossible : voir le journal",
	};

	private void Refresh()
	{
		RefreshDiscordItems();
		if (_status is not null)
		{
			_status.Header = CompanionStatus.Shared.Summary();
		}
		if (_tray is not null)
		{
			_tray.ToolTipText = CompanionStatus.Shared.ToolTip();
		}
	}

	private async Task RunEngineAsync(IClassicDesktopStyleApplicationLifetime desktop)
	{
		try
		{
			if (await engine.RunAsync(_stop.Token))
			{
				// Désinstallé (WoW absent depuis 7 jours) : l'icône disparaît, le compagnon s'arrête.
				Dispatcher.UIThread.Post(() =>
				{
					if (_tray is not null)
					{
						_tray.IsVisible = false;
					}
					desktop.Shutdown();
				});
			}
		}
		catch (OperationCanceledException)
		{
			// Arrêt demandé depuis le menu.
		}
		catch (Exception exception)
		{
			SyncService.Log($"Le compagnon s'est arrêté sur une erreur : {exception}");
			CompanionStatus.Shared.Fail("le compagnon s'est arrêté sur une erreur, voir le journal");
		}
	}

	private async Task QuitAsync(IClassicDesktopStyleApplicationLifetime desktop)
	{
		// En pleine partie : un dernier envoi avant de partir (limité à 15 s).
		if (CompanionStatus.Shared.State == CompanionState.Syncing)
		{
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
			try
			{
				await engine.SyncNowAsync(timeout.Token);
			}
			catch (OperationCanceledException)
			{
			}
		}
		SyncService.Log("Compagnon arrêté depuis son icône.");
		_stop.Cancel();
		if (_tray is not null)
		{
			_tray.IsVisible = false;
		}
		desktop.Shutdown();
	}

	private static WindowIcon LoadIcon()
	{
		using var stream = typeof(TrayApp).Assembly.GetManifestResourceStream("GuildProfessions.Companion.Assets.tray-icon.png")
			?? throw new InvalidOperationException("Icône du compagnon absente.");
		return new WindowIcon(stream);
	}

	/// <summary>Ouvre un fichier avec l'application par défaut du système.</summary>
	private static void Open(string path)
	{
		try
		{
			if (!File.Exists(path))
			{
				SyncService.Log("Journal ouvert depuis l'icône.");
			}
			if (OperatingSystem.IsMacOS())
			{
				Process.Start("open", ["-t", path]);
			}
			else if (OperatingSystem.IsLinux())
			{
				Process.Start("xdg-open", [path]);
			}
			else
			{
				Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
			}
		}
		catch (Exception exception)
		{
			SyncService.Log($"Impossible d'ouvrir {path} : {exception.Message}");
		}
	}
}
