using Microsoft.EntityFrameworkCore;

namespace GuildProfessions.Server.Data;

// Table du module Banque : contenu de la banque de guilde relevé en jeu.
public sealed partial class AppDbContext
{
	public DbSet<GuildBank> GuildBanks => Set<GuildBank>();

	private void ConfigureBanque(ModelBuilder modelBuilder)
	{
		modelBuilder.Entity<GuildBank>().HasOne<Guild>().WithMany().HasForeignKey(b => b.GuildId).OnDelete(DeleteBehavior.Cascade);
		modelBuilder.Entity<GuildBank>().HasIndex(b => b.GuildId).IsUnique();
		modelBuilder.Entity<GuildBank>().HasQueryFilter(b => b.GuildId == CurrentGuildId);
	}
}
