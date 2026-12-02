namespace GuildProfessions.Server.Data;

// Entités du module Banque. Le namespace reste GuildProfessions.Server.Data,
// comme pour les autres modules (noms d'entités de l'historique des migrations).

/// <summary>
/// Banque de guilde telle que les membres l'ont vue en jeu : une ligne par
/// guilde. Chaque onglet garde son dernier relevé (un membre ne voit que les
/// onglets permis par son rang : les autres restent tels que relevés par
/// quelqu'un d'autre). L'or et le nombre d'onglets suivent le relevé le plus récent.
/// </summary>
public sealed class GuildBank : IGuildOwned
{
	public int Id { get; set; }
	public int GuildId { get; set; }

	/// <summary>Or de la banque, en pièces de cuivre (null : jamais relevé).</summary>
	public long? Money { get; set; }

	/// <summary>Heure (secondes Unix, heure du serveur de jeu) du relevé de l'or.</summary>
	public long MoneyAt { get; set; }

	/// <summary>Nombre d'onglets achetés, au dernier relevé.</summary>
	public int TabCount { get; set; }

	/// <summary>Heure du dernier relevé (ouverture de la banque en jeu).</summary>
	public long At { get; set; }

	/// <summary>Onglets relevés, JSON [{ Index, Name, Icon, By, At, Items: [{ Slot, ItemId, Count, Name, Quality, Link }] }].</summary>
	public required string TabsJson { get; set; }

	/// <summary>
	/// Droits de vue observés en jeu, JSON [{ Rank, At, Tabs }] : pour chaque rang
	/// de la guilde, les onglets qu'il peut voir (dernière observation).
	/// </summary>
	public string AccessJson { get; set; } = "[]";

	public DateTime UpdatedUtc { get; set; }
}
