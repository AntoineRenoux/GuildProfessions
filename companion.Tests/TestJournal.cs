using System.Runtime.CompilerServices;
using GuildProfessions.Companion;

namespace GuildProfessions.Companion.Tests;

/// <summary>
/// Le journal du compagnon est global : sans ce réglage, les tests écriraient dans
/// le vrai journal du joueur (~/Library/Application Support/Guildkeep sur macOS).
/// Fixé une fois, avant tout test, vers un dossier temporaire jamais supprimé par
/// un test : un test qui nettoie son propre dossier ne se bat plus avec les
/// écritures des autres tests lancés en parallèle.
/// </summary>
internal static class TestJournal
{
	[ModuleInitializer]
	internal static void Redirect()
	{
		CompanionLog.Directory = Path.Combine(Path.GetTempPath(), "guildkeep-companion-tests");
		CompanionLog.ToConsole = false;
	}
}
