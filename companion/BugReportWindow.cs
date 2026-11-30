using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace GuildProfessions.Companion;

/// <summary>
/// Fenêtre « Signaler un bug », ouverte depuis le menu de l'icône : un seul
/// champ pour décrire le problème. Le journal du compagnon part avec le
/// ticket (7 derniers jours s'il est long).
/// </summary>
public sealed class BugReportWindow : Window
{
	private readonly TextBox _description;
	private readonly Button _send;
	private readonly TextBlock _status;

	public BugReportWindow(Func<string, CancellationToken, Task<BugReportResult>> send, WindowIcon? icon)
	{
		Title = "Guildkeep · Signaler un bug";
		Width = 480;
		Height = 360;
		MinWidth = 360;
		MinHeight = 280;
		WindowStartupLocation = WindowStartupLocation.CenterScreen;
		if (icon is not null)
		{
			Icon = icon;
		}

		var intro = new TextBlock
		{
			Text = "Explique le problème : ce que tu faisais, ce qui s'est passé, ce que tu attendais. " +
				"Le journal du compagnon est joint automatiquement.",
			TextWrapping = TextWrapping.Wrap,
		};
		_description = new TextBox
		{
			AcceptsReturn = true,
			TextWrapping = TextWrapping.Wrap,
			MaxLength = 4000,
			PlaceholderText = "Que s'est-il passé ?",
			VerticalAlignment = VerticalAlignment.Stretch,
		};
		_status = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
		_send = new Button { Content = "Envoyer", IsDefault = false };
		var cancel = new Button { Content = "Fermer" };
		cancel.Click += (_, _) => Close();
		_send.Click += async (_, _) => await SendAsync(send);

		var buttons = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			HorizontalAlignment = HorizontalAlignment.Right,
			Spacing = 8,
			Children = { cancel, _send },
		};
		var layout = new Grid
		{
			Margin = new Thickness(16),
			RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"),
			RowSpacing = 10,
		};
		Grid.SetRow(intro, 0);
		Grid.SetRow(_description, 1);
		Grid.SetRow(_status, 2);
		Grid.SetRow(buttons, 3);
		layout.Children.Add(intro);
		layout.Children.Add(_description);
		layout.Children.Add(_status);
		layout.Children.Add(buttons);
		Content = layout;
		Opened += (_, _) => _description.Focus();
	}

	private async Task SendAsync(Func<string, CancellationToken, Task<BugReportResult>> send)
	{
		var text = _description.Text ?? "";
		if (text.Trim().Length == 0)
		{
			_status.Text = BugReports.Describe(BugReportResult.Empty);
			return;
		}
		_send.IsEnabled = false;
		_description.IsEnabled = false;
		_status.Text = "Envoi en cours…";
		BugReportResult result;
		try
		{
			result = await Task.Run(() => send(text, CancellationToken.None));
		}
		catch (Exception)
		{
			result = BugReportResult.Failed;
		}
		await Dispatcher.UIThread.InvokeAsync(() =>
		{
			_status.Text = BugReports.Describe(result);
			if (result == BugReportResult.Sent)
			{
				_description.Text = "";
				// Le message de remerciement reste lisible un instant, puis la fenêtre se ferme.
				DispatcherTimer.RunOnce(Close, TimeSpan.FromSeconds(3));
			}
			else
			{
				_send.IsEnabled = true;
				_description.IsEnabled = true;
			}
		});
	}
}
