using GuildProfessions.Server.Shared.Modules;

namespace GuildProfessions.Server.Modules.Banque.Application;

/// <summary>Part de la banque dans un envoi : les onglets relevés en jeu, s'ils sont plus récents que ceux connus.</summary>
public sealed class BanqueUploadContributor(GuildBankService bank) : IUploadContributor
{
	public string Module => "Banque";

	public int Order => 70;

	public async Task<IReadOnlyList<string>> ApplyAsync(UploadContext context, ICollection<Func<Task>> afterCommit, CancellationToken ct) =>
		await bank.ApplyUploadAsync(context, ct);
}

/// <summary>Part de la banque dans l'export : son contenu connu, pour l'onglet Banque de l'addon.</summary>
public sealed class BanqueExportContributor(GuildBankService bank) : IExportContributor
{
	public string Module => "Banque";

	public int Order => 70;

	public async Task ContributeAsync(ExportDraft draft, CancellationToken ct) =>
		draft.GuildBank = await bank.GetForAsync(draft.Viewer, ct);
}
