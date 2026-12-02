# Guildkeep

L'annuaire des artisans et les commandes de craft d'une guilde **WoW: Forever**, en jeu et sur Discord.
Ouvert à toutes les guildes : un administrateur de serveur Discord crée la sienne en deux minutes.

| Composant | Rôle |
|---|---|
| [`addon/Guildkeep/`](addon/Guildkeep/) | Addon Lua (TOC 16001) : fenêtre native à trois onglets (Métiers, Membres, Commandes), ouverte par `/gkeep` ou par l'onglet ajouté à la fenêtre de guilde. Choisit les données de la guilde du personnage connecté. |
| [`server/`](server/) | API HTTP et site (ASP.NET minimal) + bot Discord (Discord.Net) + SQLite, partagés par toutes les guildes, déployés sur VPS en deux conteneurs (même image) |
| [`companion/`](companion/) | Compagnon .NET sur le PC du joueur : écrit `Data.lua` (serveur → jeu), envoie les `SavedVariables` (jeu → serveur), installe et met à jour l'addon, envoie les tickets « Signaler un bug » |

Un addon WoW n'a accès ni au réseau ni au disque : le compagnon fait le pont, sur le modèle de GatherMate2 et du WeakAuras Companion.

## Parcours d'une guilde

1. Un administrateur invite le bot sur son serveur Discord et lance **`/gkeep-setup`** (réservé au droit « Gérer le serveur ») : nom exact de la guilde en jeu, deux options (renommage des pseudos, salon des annonces), récapitulatif, création.
2. Il partage le **lien d'installation** donné par le bot : chaque joueur y télécharge le pack de la guilde, déjà configuré (`/api/v1/pack/{code}/{système}`).
3. Le joueur lance `GuildkeepCompanion` : addon installé, synchronisation automatique. Personnages dans plusieurs guildes : il lance le pack de chacune, un seul compagnon les synchronise toutes.
4. Sur Discord, trois commandes (`/gkeep help` les résume), en français ou en anglais selon la langue de chacun : **`/gkeep`** (compte, tableau, métiers, commandes de craft, profils, quêtes), **`/gkeep-raid`** (événements, réservations, présence, butin) et **`/gkeep-guild`** (annonces, charte, objectifs). Discord limite la taille d'une commande à 8 000 caractères : `server.Tests/CommandSizeTests.cs` le vérifie.

## Signaler un bug

Bouton **Signaler un bug** dans l'addon (pied de la fenêtre, `/gkeep bug`) et dans le menu du compagnon, plus `/gkeep bug` sur Discord : un seul champ texte. Le compagnon joint les journaux (celui de l'addon, gardé dans `GuildkeepDB.log`, et le sien), réduits aux 7 derniers jours quand ils sont longs, et les envoie à `POST /api/v1/bug-report`. Le serveur garde chaque ticket (table `BugReports`, hors filtre de guilde) et le transmet en message privé au propriétaire de l'application Discord, journaux en pièce jointe (`Support:DiscordUserId` pour un autre destinataire).

## Isolation des guildes

Une seule base : chaque donnée porte l'identifiant de sa guilde, et `AppDbContext` filtre toutes les lectures sur la guilde courante (fermé par défaut) et estampille toutes les écritures. La guilde courante vient du token pour l'API, du serveur Discord pour le bot. Tests dédiés : `server.Tests/GuildIsolationTests.cs`.

## Dev local

```bash
# SDK .NET 10 requis
dotnet test GuildProfessions.slnx
dotnet run --project server                # site + API sur http://localhost:5000 (migre la base)
dotnet run --project server -- bot         # bot Discord seul, dans un autre terminal (Discord:Token requis)
dotnet dotnet-ef migrations add <Nom> --project server/GuildProfessions.Server.csproj
```

Pour essayer le bot : un bot de test dans `server/appsettings.Local.json` (gitignoré, modèle : `appsettings.Local.json.example`), avec `Discord:GuildIds` = l'ID du serveur de test (commandes enregistrées immédiatement).

## Production (VPS)

`cp .env.example .env`, remplir, puis `docker compose up -d --build server bot`. En production `DISCORD_GUILD_IDS` reste vide : commandes globales, disponibles sur tout serveur qui invite le bot.

Deux conteneurs construits depuis la même image (`guildkeep-server`) : **`server`** sert le site et l'API (et migre la base au démarrage), **`bot`** lance le même programme avec l'argument `bot` (`server/Hosting/BotHost.cs`) : gateway Discord, commandes, réalignement des pseudos, purge des guildes retirées. Un crash ou une charge du bot ne touche plus le site ni l'API, et inversement. Les messages Discord que déclenche l'API (commande de craft passée depuis le jeu, annonce, ticket de bug) partent d'un client REST propre à l'API, même si le bot est arrêté. Les deux partagent la base SQLite de `./data` (journal WAL) ; le bot attend que l'API ait appliqué les migrations avant de se connecter.

Le `docker-compose.yml` du VPS (`/docker/guildprofessions`) est distinct de celui du dépôt : il doit contenir le service `bot` (copié du compose du dépôt) et `image: guildkeep-server` sous `server`. Sans eux, `scripts/deploy-server.sh` refuse de déployer.

Création du bot (une fois) : [discord.com/developers/applications](https://discord.com/developers/applications) → New Application → onglet **Bot** → Reset Token (= `DISCORD_TOKEN`), et cocher **Public Bot**. Lien d'invitation :
`https://discord.com/oauth2/authorize?client_id=<APPLICATION_ID>&scope=bot+applications.commands&permissions=134268928`
(envoyer des messages, intégrer des liens, joindre des fichiers, gérer les pseudos). Au-delà de 100 serveurs, Discord exige la vérification du bot.

## Vérifications automatiques (CI)

Chaque PR et chaque commit sur `main` passent par GitHub Actions (`.github/workflows/ci.yml`) : tests du serveur (dont l'architecture des modules et la taille des commandes Discord), du compagnon (et sa construction pour Windows, Linux et macOS), de l'addon (Lua 5.5), et pages de documentation à jour (`python3 tools/docs/build.py` commité). `main` n'accepte une fusion que si tout est vert.

## Publier une version

Toujours depuis `main`, par GitHub Actions : **Actions → Publication → Run workflow**, puis approuver dans l'environnement `production`. Le workflow rejoue toute la CI, puis :

- empaquette et publie l'addon et le compagnon sur le VPS (`scripts/package-companion.sh --deploy`, version `1.0.<nombre de commits>`) — et sur CurseForge si la case est cochée ;
- redéploie le serveur (`scripts/deploy-server.sh` : vérifie que le compose du VPS a le service `bot`, remplace `server/` dans `/docker/guildprofessions`, reconstruit l'image et relance les conteneurs `server` et `bot`, sans toucher au `docker-compose.yml` du VPS), puis vérifie `/healthz` et l'enregistrement des commandes Discord dans le journal du bot.

Une seule publication à la fois. Les compagnons installés se mettent à jour, addon compris, au prochain lancement de WoW.

Garde-fous (aussi en local) : `--deploy`, `--curseforge` et `deploy-server.sh` refusent tout autre commit qu'`origin/main` à jour et sans modification, et une version plus ancienne que celle en ligne (`GP_ALLOW_ANY_COMMIT=1` lève le premier, en urgence seulement).

Configuration une fois pour toutes (Settings du dépôt) : environnement `production` avec approbation obligatoire, secrets `VPS_SSH_KEY` (clé SSH dédiée au déploiement) et `VPS_KNOWN_HOSTS` (`ssh-keyscan 195.200.15.142`), et pour CurseForge `CURSEFORGE_TOKEN` et la variable `CURSEFORGE_PROJECT_ID`. Détail en tête de `.github/workflows/publication.yml`. Textes de la fiche CurseForge : [`docs/curseforge.md`](docs/curseforge.md).

Mac : le compagnon n'est pas encore notarisé, macOS demande une autorisation au premier lancement (expliquée dans le pack et sur le site).
