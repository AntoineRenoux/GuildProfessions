# Fiche CurseForge de Guildkeep

Textes à coller dans la console auteur CurseForge (https://authors.curseforge.com),
projet WoW, saveur **WoW: Forever**. Les publications suivantes se font avec
`scripts/package-companion.sh --deploy --curseforge` (le journal des commits de
l'addon sert de changelog, exigé par CurseForge pour chaque fichier).

## Champs du projet

Règles suivies : [moderation policies CurseForge](https://support.curseforge.com/support/solutions/articles/9000197279-moderation-policies)
— anglais d'abord, description fonctionnelle, aucun lien de téléchargement externe,
site personnel en bas de page, avatar 400×400, journal de modifications à chaque fichier.

- **Name :** Guildkeep (en anglais, sans version ni nom de jeu)
- **Summary (une phrase, différente de la description) :** Guild management for WoW: Forever: events and raid sign-ups, crafter directory, craft orders and members, synced in game and on Discord.
- **Catégorie principale :** Guild — secondaires : Professions, Chat & Communication
- **Avatar :** `branding/guildkeep-icon-400.png` (400×400, PNG, pas de WebP)
- **Licence :** à choisir (le dépôt n'en a pas encore)
- **Canal de contact recommandé :** tickets GitHub (https://github.com/AntoineRenoux/GuildProfessions/issues)

## Description (Markdown)

```markdown
**Guildkeep** turns your guild window into a guild office: guild events with raid sign-ups and rosters, a searchable directory of who can craft what, craft orders between members, and a sheet for every member. Free, no account, no password.

## What it adds in game

**A Guildkeep tab in the guild window**, also opened with `/gkeep` (`/gkeep events`, `/gkeep presence`, `/gkeep quests`, `/gkeep bank`, `/gkeep guild` and `/gkeep profiles` go straight there). Ten tabs, each one a module you can turn off in the game options:

Every tab comes with a short, skippable step-by-step tutorial the first time you open it (replay it with the « ? » button or `/gkeep tuto`). Something wrong? **Report a bug** at the bottom of the window (or `/gkeep bug`): the report reaches the Guildkeep team with the addon and companion logs. The full guide, with step-by-step tutorials for players and officers, is on the website: https://guildkeep.warpvault.com/docs/

**Dashboard**
- The window opens on a dashboard: upcoming events and your answer, unread announcements and goals, your craft orders, your attendance rate, your onboarding, group quests and the guild bank, one card per module with a button to jump to its tab.
- Five color themes (guild gold, silver, emerald, arcane, ember) in the options, on the dashboard or with `/gkeep theme`.

**Events**
- Plan raids, dungeons, PvP or any outing, in a list or a month calendar.
- Sign up in one click with your role (tank, healer, melee or ranged DPS), spec and a note: attending, tentative or not attending.
- Set a target composition; the event shows confirmed players and sign-ups per role against it.
- The organizer and officers build the roster: confirm, standby, bench. Invite every confirmed player online in one click (the raid is formed for you) or copy the roster for Discord.
- Soft reserves: one item per priority (high, normal, low) by shift-clicking it, with conflicts and a warning on gear your class cannot use. Officers enter reserves for players without the addon, hard-reserve items and lock reserves (only confirmed players then count), with an optional switch to master looter.
- Raid night: assign the raid lead, summoner, consumables and repair bot duties, check a pre-raid list (missing roles, unplaced or tentative players, reserve conflicts, empty duties) and copy the whole night for Discord.
- Changes reach guildmates who are online right away, and everyone else through the guild's sync.

**Attendance**
- Attendance is recorded in game while you raid: who from the guild is actually there and online, minute by minute. Signing up never counts as attending; a raid counts once 5 guild members are in it together.
- Epic and better loot received by guild members is recorded from the loot messages.
- Attendance rate over 30, 60 and 90 days for every raider, compared with the previous 30 days, plus each player's raids and loot.
- Officers correct attendance (present, absent, excused) and void loot (disenchanted, mistakes); corrections stay separate from what was recorded.

**Guild**
- Officers post announcements (from reusable templates, optionally about an event); everyone sees unread ones at login and in the tab, and they can be posted to a Discord channel.
- The guild handbook: rules, loot rules and any section the officers write.
- Guild goals with a target (200 flasks for the raid, gold for repairs…): members add their contributions and everyone follows the progress.
- Event reminders: a personal alert before events you signed up for, and a one-click reminder to signed-up players in guild chat for organizers.

**Profiles**
- One profile per player: main character, alts, roles (tank, healer, melee or ranged DPS), availability and a note for officers.
- Talents are read automatically for each of your characters (points per tree and main tree), along with the addon version.
- Arrivals and departures: the addon spots who joined or left the guild roster and keeps a 90-day log.
- Onboarding checklist for newcomers (Discord, main, profile, handbook, introduction): players tick their own steps, officers follow every newcomer and copy a reminder for guild chat or Discord.

**Quests**
- Every elite, dungeon and raid quest in members' quest logs, grouped by zone or dungeon, with who has it, who is online and whose objectives are done.
- "Only my quests" filter; quests you have already turned in are hidden.
- Whisper or invite the others in one click, and share the quest with your group through the game's quest sharing.

**Guild bank**
- Open the guild bank at a banker as usual: the addon records the exact content of every tab you can see, one after the other, plus the guild's gold, and follows deposits and withdrawals while the bank is open.
- After your next `/reload`, the whole guild sees it in the Bank tab, without visiting a banker: each tab as a 98-slot grid with tooltips, the whole bank item by item, and a search with quantities per tab.
- Each tab keeps its latest record: a member who can't see an officer tab doesn't erase what an officer recorded. Who recorded each tab, and when, is always shown.
- Restricted tabs stay restricted: everyone only sees the tabs their guild rank can see in game, in the addon and on Discord.

**Professions**
- Every member's professions with their level and rank, coloured by progress.
- Search any recipe by name ("flask", "robe"): only the crafters who know it stay in the list.
- Filter by profession and by minimum skill level, sort by name, profession, level or number of recipes.
- "Voir (N)" (View) opens a crafter's full recipe list, searchable; shift-click links a recipe in chat.

**Orders**
- Ask every crafter of the guild at once: pick the recipe from the guild catalog, set a quantity and a note. Crafters who know the recipe are notified; open requests expire after five days.
- Crafters offer to make it (with a note: price, delay…); your request title turns green when offers arrive, and you pick one. You can still order directly from a given crafter.
- Order a recipe from a crafter in two clicks: the order window lists every reagent to send, how many you already carry, and which ones another member can craft for you (with the full reagent tree).
- Delivery tracking: the crafter marks the order ready to trade or mailed, you confirm receipt. Trading and mailing stay manual, in game.
- Filters: everything, to craft for me, my requests, requests I can make, my offers.
- The guild recipe catalog grows as members open their profession windows (every recipe shown, learned or not), Cooking included.

**Members**
- Every member's characters with class, level and who is online.
- A character sheet with the gear scanned at their last logout, item quality colours and a 3D preview.

**Your own data is read automatically**: professions and gear when you log in, recipes the first time you open each profession window (a chat message confirms how many were read). Characters outside your guild are never scanned.

## Sharing with your guild

An addon cannot reach the internet, so guild data travels in one of two ways:

- **Copy and paste, no extra software.** Export your data from the addon window and send it with the Guildkeep Discord bot (`/gkeep import`); get the guild's data back with `/gkeep export` and paste it into the addon (Import button).
- **Automatic sync.** Your guild admin sets Guildkeep up on Discord with `/gkeep-setup` and shares the guild's install guide. A small companion app then syncs everything in the background while you play, the way well-known companion apps for other addons do. It never launches or changes the game, and only reads and writes the Guildkeep addon's own files.

On Discord, commands live under `/gkeep`, `/gkeep-raid` and `/gkeep-guild` (in English or French, following each user's Discord language): your dashboard, events (list, details and roster, sign up, and for organizers and officers create, edit, cancel and place players), loot reserves, support duties and the pre-raid checklist, attendance rates and loot history, shared quests, the guild bank (gold, tabs, item search), announcements, the handbook and guild goals, player profiles, arrivals and the onboarding checklist, who can craft a recipe, a character's recipes, the whole directory, the recipe catalog, craft orders and open requests with offers and delivery steps, with direct-message notifications.

## Good to know

- Built for **WoW: Forever** (interface 16001).
- **The in-game interface is in French for now**; an English translation is planned. The Discord bot already speaks English and French.
- Each guild's data is isolated from other guilds. Guildkeep never asks for a password, an email or a Battle.net account.
- Bug reports and suggestions: GitHub issues, link below.

---

**Français.** Guildkeep ajoute un onglet à la fenêtre de guilde : les événements et inscriptions aux raids (rôles, composition, roster), l'annuaire des artisans et de leurs recettes, les commandes de craft entre membres (avec les composants à envoyer), la fiche et le profil de chaque membre (principal, rerolls, rôles) et l'accueil des nouveaux. Partage avec la guilde par le bot Discord, en copier-coller ou automatiquement avec l'app compagnon. Gratuit, sans compte.

---

Website and setup guide: https://guildkeep.warpvault.com · Source code and issues: https://github.com/AntoineRenoux/GuildProfessions · Privacy: https://guildkeep.warpvault.com/confidentialite.html

*World of Warcraft is a trademark of Blizzard Entertainment. Guildkeep is not affiliated with or endorsed by Blizzard Entertainment.*
```
