using System.Text;
using Discord;
using Discord.WebSocket;
using GuildProfessions.Server.Data;
using GuildProfessions.Server.Services;
using GuildProfessions.Server.Shared;

namespace GuildProfessions.Server.Discord;

/// <summary>
/// Transmet chaque ticket « Signaler un bug » en message privé au propriétaire
/// de l'application Discord (ou à Support:DiscordUserId s'il est réglé), les
/// journaux en pièce jointe : aucun salon ni réglage à prévoir sur le VPS.
/// </summary>
public sealed class BugReportNotifier(DiscordSocketClient client, IConfiguration config, ILogger<BugReportNotifier> logger)
	: IBugReportNotifier
{
	private static readonly Color Red = new(0xD9, 0x4F, 0x4F);
	private ulong? _recipient;

	public async Task<bool> NotifyAsync(BugReport report, CancellationToken ct)
	{
		if (client.ConnectionState != ConnectionState.Connected)
		{
			return false;
		}
		var recipientId = await RecipientAsync();
		if (recipientId is null)
		{
			logger.LogWarning("Ticket #{Id} : aucun destinataire (propriétaire de l'application introuvable).", report.Id);
			return false;
		}
		var user = await client.Rest.GetUserAsync(recipientId.Value);
		if (user is null)
		{
			return false;
		}
		var channel = await user.CreateDMChannelAsync();
		var embed = Describe(report);
		if (string.IsNullOrEmpty(report.Log))
		{
			await channel.SendMessageAsync(embed: embed);
		}
		else
		{
			using var stream = new MemoryStream(Encoding.UTF8.GetBytes(report.Log));
			await channel.SendFileAsync(new FileAttachment(stream, $"guildkeep-bug-{report.Id}.log"), embed: embed);
		}
		return true;
	}

	public static Embed Describe(BugReport report)
	{
		var source = report.Source switch
		{
			"addon" => "Addon",
			"discord" => "Discord",
			_ => "Compagnon",
		};
		var embed = new EmbedBuilder()
			.WithColor(Red)
			.WithTitle($"🐞 Ticket #{report.Id} · {source}")
			.WithDescription(Text.Ellipsize(report.Description, 4000))
			.WithTimestamp(new DateTimeOffset(DateTime.SpecifyKind(report.CreatedUtc, DateTimeKind.Utc)))
			.AddField("Guilde", Field(report.GuildName), inline: true)
			.AddField("Envoyé par", Field(report.Reporter), inline: true);
		if (report.Character is { Length: > 0 })
		{
			embed.AddField("Personnage", Field(report.Character), inline: true);
		}
		var versions = string.Join(" · ", new[]
		{
			report.AddonVersion is { Length: > 0 } addon ? $"addon {addon}" : null,
			report.CompanionVersion is { Length: > 0 } companion ? $"compagnon {companion}" : null,
			report.OperatingSystem,
		}.Where(part => !string.IsNullOrEmpty(part)));
		if (versions.Length > 0)
		{
			embed.AddField("Versions", Field(versions));
		}
		if (string.IsNullOrEmpty(report.Log))
		{
			embed.WithFooter("Sans journal");
		}
		return embed.Build();
	}

	private static string Field(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : Text.Ellipsize(value, 1000);

	private async Task<ulong?> RecipientAsync()
	{
		if (_recipient is not null)
		{
			return _recipient;
		}
		if (ulong.TryParse(config["Support:DiscordUserId"], out var configured))
		{
			return _recipient = configured;
		}
		var application = await client.GetApplicationInfoAsync();
		// Application d'équipe : le propriétaire de l'équipe.
		var owner = application.Team?.OwnerUserId ?? application.Owner?.Id;
		return _recipient = owner;
	}
}
