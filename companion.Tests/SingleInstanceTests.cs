using GuildProfessions.Companion;
using Xunit;

namespace GuildProfessions.Companion.Tests;

/// <summary>Une seule instance par poste, mais la nouvelle version attend que l'ancienne libère le verrou.</summary>
public sealed class SingleInstanceTests
{
	[Fact]
	public async Task Lock_Should_WaitForThePreviousInstance_ThenTakeIt()
	{
		var dir = Directory.CreateTempSubdirectory("gk-lock-").FullName;
		try
		{
			var first = SingleInstance.TryAcquire(dir);
			Assert.NotNull(first);
			Assert.Null(SingleInstance.TryAcquire(dir)); // sans attente : déjà pris

			// L'ancienne version rend le verrou en partant, une demi-seconde plus tard.
			_ = Task.Delay(500).ContinueWith(_ => first!.Dispose());
			var started = DateTime.UtcNow;
			using var second = await Task.Run(() => SingleInstance.TryAcquire(dir, TimeSpan.FromSeconds(5)));
			Assert.NotNull(second);
			Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(4), "pris dès qu'il se libère");

			Assert.Null(SingleInstance.TryAcquire(dir, TimeSpan.FromMilliseconds(300))); // toujours en double : on abandonne
		}
		finally
		{
			Directory.Delete(dir, recursive: true);
		}
	}
}
