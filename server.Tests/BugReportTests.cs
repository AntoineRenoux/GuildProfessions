using GuildProfessions.Server.Data;
using GuildProfessions.Server.Discord;
using GuildProfessions.Server.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GuildProfessions.Server.Tests;

/// <summary>« Signaler un bug » : le ticket est toujours gardé, transmis quand c'est possible, jamais en double.</summary>
public sealed class BugReportTests : IDisposable
{
	private readonly SqliteConnection _connection = new("Data Source=:memory:");
	private readonly AppDbContext _db;
	private readonly FakeNotifier _notifier = new();
	private readonly Guild _guild;

	public BugReportTests()
	{
		_connection.Open();
		_db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
		_db.Database.Migrate();
		_guild = TestGuilds.Create(_db, "FORMER HOPE", "former-hope");
	}

	public void Dispose()
	{
		_db.Dispose();
		_connection.Dispose();
	}

	private BugReports Service() => new(_db, _notifier, NullLogger<BugReports>.Instance);

	[Fact]
	public async Task Report_Should_BeSaved_WithItsLog_AndForwarded()
	{
		var outcome = await Service().SubmitAsync(_guild, new BugReportInput("  La fenêtre ne s'ouvre plus  ", "addon",
			Character: "Nayra Ombrelune", AddonVersion: "1.0.120", Log: "2026-11-30 [10:00:00] Up-sync en échec", ClientId: "abc"));

		Assert.Equal(BugReportOutcome.Saved, outcome);
		var report = await _db.BugReports.SingleAsync();
		Assert.Equal(("La fenêtre ne s'ouvre plus", "addon", _guild.Id, "FORMER HOPE"),
			(report.Description, report.Source, report.GuildId, report.GuildName));
		Assert.Contains("Up-sync en échec", report.Log);
		Assert.NotNull(report.ForwardedUtc);
		Assert.Single(_notifier.Sent);
	}

	[Fact]
	public async Task SameReport_Sent_Twice_Should_BeKeptOnce()
	{
		var input = new BugReportInput("Bug", "addon", ClientId: "id-1");
		Assert.Equal(BugReportOutcome.Saved, await Service().SubmitAsync(_guild, input));
		Assert.Equal(BugReportOutcome.Duplicate, await Service().SubmitAsync(_guild, input));
		Assert.Equal(1, await _db.BugReports.CountAsync());
		Assert.Single(_notifier.Sent);
	}

	[Fact]
	public async Task EmptyReport_Should_BeRefused()
	{
		Assert.Equal(BugReportOutcome.Empty, await Service().SubmitAsync(_guild, new BugReportInput("   ", "companion")));
		Assert.Equal(0, await _db.BugReports.CountAsync());
	}

	[Fact]
	public async Task Guild_Should_BeLimited_PerHour()
	{
		for (var i = 0; i < BugReports.MaxPerGuildPerHour; i++)
		{
			Assert.Equal(BugReportOutcome.Saved, await Service().SubmitAsync(_guild, new BugReportInput($"Bug {i}", "discord")));
		}
		Assert.Equal(BugReportOutcome.TooMany, await Service().SubmitAsync(_guild, new BugReportInput("Encore", "discord")));
	}

	[Fact]
	public async Task Report_Should_BeKept_WhenTheMessageCannotBeSent()
	{
		_notifier.Fail = true;
		Assert.Equal(BugReportOutcome.Saved, await Service().SubmitAsync(_guild, new BugReportInput("Bug", "companion")));
		var report = await _db.BugReports.SingleAsync();
		Assert.Null(report.ForwardedUtc);
	}

	[Fact]
	public async Task LongLog_Should_KeepItsEnd()
	{
		var log = new string('a', BugReports.MaxLogLength) + "DERNIÈRE LIGNE";
		await Service().SubmitAsync(_guild, new BugReportInput("Bug", "companion", Log: log));
		var report = await _db.BugReports.SingleAsync();
		Assert.Equal(BugReports.MaxLogLength, report.Log!.Length);
		Assert.EndsWith("DERNIÈRE LIGNE", report.Log);
	}

	[Fact]
	public void Message_Should_ShowWhereTheReportComesFrom()
	{
		var embed = BugReportNotifier.Describe(new BugReport
		{
			Id = 12, Source = "addon", Description = "Plantage", GuildName = "FORMER HOPE", Reporter = "Nayra",
			AddonVersion = "1.0.120", CompanionVersion = "1.0.120", OperatingSystem = "Windows", CreatedUtc = DateTime.UtcNow,
		});
		Assert.Contains("#12", embed.Title);
		Assert.Contains("Addon", embed.Title);
		Assert.Contains(embed.Fields, f => f.Value.Contains("addon 1.0.120"));
		Assert.Equal("Sans journal", embed.Footer?.Text);
	}

	private sealed class FakeNotifier : IBugReportNotifier
	{
		public List<int> Sent { get; } = [];
		public bool Fail { get; set; }

		public Task<bool> NotifyAsync(BugReport report, CancellationToken ct)
		{
			if (Fail)
			{
				throw new InvalidOperationException("Discord indisponible");
			}
			Sent.Add(report.Id);
			return Task.FromResult(true);
		}
	}
}
