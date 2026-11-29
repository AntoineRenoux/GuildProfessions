namespace GuildProfessions.Companion;

/// <summary>
/// Verrou « un seul compagnon par poste » : un fichier ouvert en exclusif
/// tant que le compagnon tourne (libéré par le système s'il plante).
/// </summary>
public static class SingleInstance
{
	/// <summary>
	/// Prend le verrou ; s'il est tenu, réessaie pendant <paramref name="wait"/> : après une mise
	/// à jour, la nouvelle version démarre pendant que l'ancienne termine son arrêt.
	/// </summary>
	public static IDisposable? TryAcquire(string directory, TimeSpan wait = default)
	{
		Directory.CreateDirectory(directory);
		var deadline = DateTime.UtcNow + wait;
		while (true)
		{
			try
			{
				return new FileStream(Path.Combine(directory, "companion.lock"), FileMode.OpenOrCreate,
					FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
			}
			catch (IOException) when (DateTime.UtcNow < deadline)
			{
				Thread.Sleep(250);
			}
			catch (IOException)
			{
				return null;
			}
		}
	}
}
