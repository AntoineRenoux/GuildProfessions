using System.Globalization;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using GuildProfessions.Companion.Lua;

namespace GuildProfessions.Companion;

/// <summary>Un ticket « Signaler un bug », tel qu'envoyé au serveur (POST /api/v1/bug-report).</summary>
public sealed record BugReportPayload(
	string Id,
	string Description,
	string Source,
	string? Reporter,
	string? Character,
	string? AddonVersion,
	string? CompanionVersion,
	string? OperatingSystem,
	string? Log);

/// <summary>Un ticket écrit dans l'addon (GuildkeepDB.bugReports), en attente d'envoi par le compagnon.</summary>
public sealed record AddonBugReport(string Id, string Text, long At, string? Character, string? Guild, string? AddonVersion,
	IReadOnlyList<string> Log);

public enum BugReportResult { Sent, NoGuild, Empty, TooMany, Unauthorized, Failed }

/// <summary>
/// « Signaler un bug » : un champ texte, et les journaux de l'application
/// joints au ticket (7 derniers jours seulement quand ils sont trop longs).
/// Bouton du menu de l'icône, ou ticket écrit dans l'addon et envoyé à la
/// synchro suivante.
/// </summary>
public static class BugReports
{
	/// <summary>Au-delà, les journaux sont jugés trop longs : seuls les 7 derniers jours partent.</summary>
	public const int LongLogChars = 200_000;

	public const int KeepDays = 7;

	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	/// <summary>Journal du compagnon (ancien puis actuel), réduit aux 7 derniers jours s'il est trop long.</summary>
	public static string CompanionLogText(DateTime now)
	{
		var builder = new StringBuilder();
		var current = CompanionLog.FilePath;
		var old = Path.Combine(Path.GetDirectoryName(current)!, Path.GetFileNameWithoutExtension(current) + ".old" + Path.GetExtension(current));
		foreach (var path in new[] { old, current })
		{
			try
			{
				if (File.Exists(path))
				{
					// Partage en écriture : le compagnon continue d'écrire son journal pendant la lecture.
					using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
					using var reader = new StreamReader(stream);
					builder.Append(reader.ReadToEnd());
				}
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				builder.AppendLine($"(journal {Path.GetFileName(path)} illisible : {exception.Message})");
			}
		}
		return LastDaysIfLong(builder.ToString(), now);
	}

	/// <summary>
	/// Garde tout si le texte est court ; sinon, seulement les lignes des
	/// 7 derniers jours. Une ligne commence par sa date (« 2026-11-30 [10:00:00] … ») ;
	/// une ligne sans date (suite d'une erreur sur plusieurs lignes) suit le sort de la précédente.
	/// </summary>
	public static string LastDaysIfLong(string text, DateTime now, int longChars = LongLogChars, int days = KeepDays)
	{
		if (text.Length <= longChars)
		{
			return text;
		}
		var since = now.Date.AddDays(-days);
		var builder = new StringBuilder();
		var keep = false;
		foreach (var line in text.Split('\n'))
		{
			if (LineDate(line) is { } date)
			{
				keep = date >= since;
			}
			if (keep)
			{
				builder.Append(line).Append('\n');
			}
		}
		return builder.ToString().TrimEnd('\n') + (builder.Length > 0 ? "\n" : "");
	}

	private static DateTime? LineDate(string line) =>
		line.Length >= 10 && DateTime.TryParseExact(line[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
			? date
			: null;

	/// <summary>Journaux joints au ticket : celui de l'addon (s'il y en a un), puis celui du compagnon.</summary>
	public static string ComposeLog(IReadOnlyList<string>? addonLog, DateTime now)
	{
		var builder = new StringBuilder();
		if (addonLog is { Count: > 0 })
		{
			builder.AppendLine("===== Journal de l'addon =====");
			builder.AppendLine(LastDaysIfLong(string.Join('\n', addonLog), now));
			builder.AppendLine();
		}
		builder.AppendLine("===== Journal du compagnon =====");
		builder.Append(CompanionLogText(now));
		return builder.ToString();
	}

	public static string OperatingSystem() => RuntimeInformation.OSDescription.Trim();

	/// <summary>Guilde à qui envoyer : celle nommée par le ticket si le poste la connaît, sinon la première.</summary>
	public static GuildEntry? GuildFor(IReadOnlyList<GuildEntry> guilds, string? guildName) =>
		guilds.FirstOrDefault(g => guildName is { Length: > 0 } && GuildStore.SameGuild(g.Name, guildName))
		?? guilds.FirstOrDefault(g => g.Token.Length > 0);

	/// <summary>Ticket écrit depuis le menu du compagnon.</summary>
	public static BugReportPayload FromCompanion(string description, GuildEntry guild, DateTime now) => new(
		Guid.NewGuid().ToString("N"),
		description.Trim(),
		"companion",
		guild.DiscordName.Length > 0 ? guild.DiscordName : null,
		null,
		null,
		SelfUpdater.DisplayVersion,
		OperatingSystem(),
		ComposeLog(null, now));

	/// <summary>Ticket écrit dans l'addon : son propre journal passe avant celui du compagnon.</summary>
	public static BugReportPayload FromAddon(AddonBugReport report, GuildEntry guild, DateTime now) => new(
		"addon-" + report.Id,
		report.Text.Trim(),
		"addon",
		guild.DiscordName.Length > 0 ? guild.DiscordName : report.Character,
		report.Character,
		report.AddonVersion,
		SelfUpdater.DisplayVersion,
		OperatingSystem(),
		ComposeLog(report.Log, now));

	/// <summary>Tickets écrits dans l'addon (GuildkeepDB.bugReports) ; illisibles ou vides : ignorés.</summary>
	public static List<AddonBugReport> ReadAddonReports(string luaContent)
	{
		var reports = new List<AddonBugReport>();
		var db = LuaParser.ParseSavedVariable(luaContent, "GuildkeepDB");
		if (db.GetTable("bugReports") is not { } table)
		{
			return reports;
		}
		foreach (var value in table.Items.Concat(table.Map.Values))
		{
			if (value.AsTable() is not { } entry || entry.GetString("id") is not { Length: > 0 } id ||
				entry.GetString("text") is not { } text || text.Trim().Length == 0)
			{
				continue;
			}
			var log = entry.GetTable("log")?.Items.Select(line => line.AsString()).OfType<string>().ToList() ?? [];
			reports.Add(new AddonBugReport(id, text, entry.GetLong("at") ?? 0, entry.GetString("character"),
				entry.GetString("guild"), entry.GetString("version"), log));
		}
		return reports;
	}

	public static async Task<BugReportResult> SendAsync(HttpClient http, Uri apiBase, GuildEntry guild, BugReportPayload payload,
		CancellationToken ct)
	{
		if (payload.Description.Length == 0)
		{
			return BugReportResult.Empty;
		}
		using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(apiBase, "api/v1/bug-report"));
		if (guild.UploadToken.Length > 0)
		{
			request.Headers.Add("X-Upload-Token", guild.UploadToken);
		}
		else
		{
			request.Headers.Add("X-Guild-Token", guild.Token);
		}
		request.Content = JsonContent.Create(payload, options: JsonOptions);
		using var response = await http.SendAsync(request, ct);
		return response.StatusCode switch
		{
			System.Net.HttpStatusCode.OK => BugReportResult.Sent,
			System.Net.HttpStatusCode.BadRequest => BugReportResult.Empty,
			System.Net.HttpStatusCode.TooManyRequests => BugReportResult.TooMany,
			System.Net.HttpStatusCode.Unauthorized => BugReportResult.Unauthorized,
			_ => BugReportResult.Failed,
		};
	}

	public static string Describe(BugReportResult result) => result switch
	{
		BugReportResult.Sent => "Merci ! Ton ticket est parti à l'équipe Guildkeep, avec le journal.",
		BugReportResult.NoGuild => "Aucune guilde sur ce poste : lance d'abord le pack de ta guilde depuis son lien d'installation.",
		BugReportResult.Empty => "Décris le problème en quelques mots avant d'envoyer.",
		BugReportResult.TooMany => "Beaucoup de tickets envoyés par ta guilde cette heure-ci : réessaie un peu plus tard.",
		BugReportResult.Unauthorized => "Le serveur ne reconnaît plus ta guilde : relance le pack depuis son lien d'installation.",
		_ => "Envoi impossible (serveur injoignable ?). Réessaie dans un moment.",
	};
}
