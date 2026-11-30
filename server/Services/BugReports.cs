using GuildProfessions.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace GuildProfessions.Server.Services;

/// <summary>Ce qu'un joueur envoie avec « Signaler un bug » (addon, compagnon ou Discord).</summary>
public sealed record BugReportInput(
	string Description,
	string Source,
	string? Reporter = null,
	string? Character = null,
	string? AddonVersion = null,
	string? CompanionVersion = null,
	string? OperatingSystem = null,
	string? Log = null,
	string? ClientId = null);

public enum BugReportOutcome
{
	Saved,
	/// <summary>Même ticket déjà reçu (renvoi du compagnon) : rien de neuf, réponse identique.</summary>
	Duplicate,
	Empty,
	TooMany,
}

/// <summary>Transmet un ticket à l'équipe (message privé Discord au propriétaire du bot).</summary>
public interface IBugReportNotifier
{
	/// <summary>true si le ticket est bien parti.</summary>
	Task<bool> NotifyAsync(BugReport report, CancellationToken ct);
}

/// <summary>
/// « Signaler un bug » : le ticket est gardé en base (jamais perdu, même bot
/// déconnecté), puis transmis à l'équipe avec ses journaux en pièce jointe.
/// </summary>
public sealed class BugReports(AppDbContext db, IBugReportNotifier notifier, ILogger<BugReports> logger)
{
	public const int MaxDescriptionLength = 4000;

	/// <summary>Journaux gardés au plus (les plus récents) : le compagnon en a déjà retiré tout ce qui dépasse 7 jours.</summary>
	public const int MaxLogLength = 2_000_000;

	/// <summary>Au-delà, une guilde attend une heure : un ticket par minute, c'est déjà une panne, pas un abus.</summary>
	public const int MaxPerGuildPerHour = 20;

	public static readonly string[] Sources = ["addon", "companion", "discord"];

	public async Task<BugReportOutcome> SubmitAsync(Guild guild, BugReportInput input, CancellationToken ct = default)
	{
		var description = input.Description?.Trim() ?? "";
		if (description.Length == 0)
		{
			return BugReportOutcome.Empty;
		}
		var clientId = Clip(input.ClientId, 64);
		if (clientId is not null &&
			await db.BugReports.AnyAsync(r => r.GuildId == guild.Id && r.ClientId == clientId, ct))
		{
			return BugReportOutcome.Duplicate;
		}
		var since = DateTime.UtcNow.AddHours(-1);
		if (await db.BugReports.CountAsync(r => r.GuildId == guild.Id && r.CreatedUtc >= since, ct) >= MaxPerGuildPerHour)
		{
			return BugReportOutcome.TooMany;
		}

		var report = new BugReport
		{
			GuildId = guild.Id,
			GuildName = guild.Name,
			Source = Sources.Contains(input.Source) ? input.Source : "companion",
			Description = Clip(description, MaxDescriptionLength)!,
			Reporter = Clip(input.Reporter, 200) ?? "",
			Character = Clip(input.Character, 100),
			AddonVersion = Clip(input.AddonVersion, 40),
			CompanionVersion = Clip(input.CompanionVersion, 40),
			OperatingSystem = Clip(input.OperatingSystem, 100),
			Log = Tail(input.Log, MaxLogLength),
			ClientId = clientId,
			CreatedUtc = DateTime.UtcNow,
		};
		db.BugReports.Add(report);
		await db.SaveChangesAsync(ct);
		logger.LogInformation("Ticket #{Id} reçu ({Source}, guilde {Guild}).", report.Id, report.Source, guild.Name);

		try
		{
			if (await notifier.NotifyAsync(report, ct))
			{
				report.ForwardedUtc = DateTime.UtcNow;
				await db.SaveChangesAsync(ct);
			}
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			// Le ticket est en base : l'envoi du message privé n'est qu'un confort.
			logger.LogWarning(exception, "Ticket #{Id} gardé mais pas transmis en message privé.", report.Id);
		}
		return BugReportOutcome.Saved;
	}

	private static string? Clip(string? text, int max)
	{
		var trimmed = text?.Trim();
		if (string.IsNullOrEmpty(trimmed))
		{
			return null;
		}
		return trimmed.Length <= max ? trimmed : trimmed[..max];
	}

	/// <summary>Garde la fin : en cas de bug, ce sont les dernières lignes qui comptent.</summary>
	public static string? Tail(string? text, int max)
	{
		if (string.IsNullOrEmpty(text))
		{
			return null;
		}
		return text.Length <= max ? text : text[^max..];
	}
}
