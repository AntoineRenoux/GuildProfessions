-- Banque de guilde : relevé à l'ouverture de la banque, onglet par onglet,
-- suivi des dépôts et retraits, fusion avec les données du serveur et onglet « Banque ».

local T = require("helpers")
local tests = {}
local function test(name, fn)
	tests[#tests + 1] = { name = name, fn = fn }
end

local function Link(id, name, quality)
	return ("|cff1eff00|Hitem:%d::::::::60:::::|h[%s]|h|r"):format(id, name), quality or 2
end

local function Slot(id, name, count, quality)
	local link, q = Link(id, name, quality)
	return { link = link, count = count, quality = q }
end

-- Banque de trois onglets ; le troisième est réservé aux officiers.
local function Bank()
	return {
		money = 1234567,
		tabs = {
			{ name = "Consommables", items = { [1] = Slot(13444, "Potion de mana majeure", 20), [8] = Slot(13446, "Potion de soins majeure", 5) } },
			{ name = "Composants", items = { [3] = Slot(12360, "Barre d'arcanite", 2, 3) } },
			{ name = "Officiers", viewable = false, items = { [1] = Slot(19019, "Serre-tonnerre", 1, 5) } },
		},
	}
end

local function Store(game)
	return game.env.GuildkeepDB.guildBanks["former hope"]
end

test("ouvrir la banque relève chaque onglet visible, l'un après l'autre, avec l'or", function()
	local game = T.Started({ settings = T.Settings(), guildBank = Bank() })
	game:OpenGuildBank()
	T.equal(#game.bankQueries, 1, "un seul onglet demandé à la fois")
	T.equal(game:AnswerBankQueries(), 2, "les deux onglets visibles sont demandés, pas celui des officiers")

	local store = Store(game)
	T.equal(store.money, 1234567, "or relevé")
	T.equal(store.tabCount, 3, "nombre d'onglets")
	T.equal(store.by, "Thorgal Marteau", "relevé par le personnage connecté")
	T.check(store.tabs[3] == nil, "onglet des officiers non relevé")
	local tab = store.tabs[1]
	T.equal(tab.name, "Consommables", "nom de l'onglet")
	T.equal(#tab.items, 2, "deux emplacements occupés")
	T.equal(tab.items[2].slot, 8, "emplacement exact")
	T.equal(tab.items[1].count, 20, "quantité")
	T.equal(tab.items[1].name, "Potion de mana majeure", "nom lu dans le lien")
	T.equal(tab.items[1].link, "item:13444::::::::60:::::", "chaîne d'objet gardée (suffixes, enchantements)")
	T.equal(store.tabs[2].items[1].quality, 3, "qualité")

	game:CloseGuildBank()
	T.check(T.find(game:PlainPrints(), "banque de guilde relevée (2 onglets)"), "le joueur sait que la guilde la verra après son /reload")
	T.CheckClean(game)
end)

test("un dépôt pendant que la banque est ouverte met l'onglet à jour", function()
	local game = T.Started({ settings = T.Settings(), guildBank = Bank() })
	game:OpenGuildBank()
	game:AnswerBankQueries()
	local before = Store(game).tabs[2].at
	game.guildBank.tabs[2].items[4] = Slot(7076, "Terre essentielle", 10)
	game:Fire("GUILDBANKBAGSLOTS_CHANGED")
	game:RunTimers()
	local tab = Store(game).tabs[2]
	T.equal(#tab.items, 2, "le dépôt est relevé")
	T.check(tab.at > before, "heure du relevé avancée")
	T.CheckClean(game)
end)

test("un onglet lu vide alors qu'il était rempli est redemandé avant d'y croire", function()
	local db = { guildBanks = { ["former hope"] = { guild = "FORMER HOPE", tabs = {
		[1] = { index = 1, name = "Consommables", at = T.NOW - 100, by = "Nayra Solen", items = { { slot = 1, id = 13444, count = 3 } } },
	} } } }
	local game = T.Started({ settings = T.Settings(), db = db, guildBank = Bank() })
	game:OpenGuildBank()
	-- Un événement arrive avant le contenu de l'onglet demandé (celui affiché par le jeu).
	game:Fire("GUILDBANKBAGSLOTS_CHANGED")
	T.equal(Store(game).tabs[1].by, "Nayra Solen", "l'ancien relevé n'est pas écrasé par un onglet vide")
	T.equal(#game.bankQueries, 2, "l'onglet est redemandé")
	game:AnswerBankQueries()
	T.equal(#Store(game).tabs[1].items, 2, "puis lu pour de bon")
	T.CheckClean(game)
end)

test("sans réponse du jeu, un onglet vide n'est pas enregistré et la lecture continue", function()
	local game = T.Started({ settings = T.Settings(), guildBank = Bank() })
	game:OpenGuildBank()
	game:RunTimers() -- délai écoulé pour l'onglet 1, puis pour l'onglet 2
	T.check(Store(game).tabs[1] == nil and Store(game).tabs[2] == nil, "rien d'enregistré sans contenu reçu")
	T.equal(#game.bankQueries, 2, "les deux onglets ont été demandés")
	T.CheckClean(game)
end)

test("serveur et relevé local : chaque onglet garde le plus récent, l'onglet des officiers vient du serveur", function()
	local server = T.ServerData({ guildBank = {
		money = 500, moneyAt = T.NOW - 1000, tabCount = 3, at = T.NOW - 1000,
		tabs = {
			{ index = 1, name = "Consommables", by = "Nayra Solen", at = T.NOW - 1000, items = { { slot = 1, id = 13444, count = 1, name = "Potion de mana majeure" } } },
			{ index = 3, name = "Officiers", by = "Elaria Brume", at = T.NOW - 1000, items = { { slot = 1, id = 19019, count = 1, name = "Serre-tonnerre", quality = 5 } } },
		},
	} })
	local game = T.Started({ settings = T.Settings(), serverData = server, guildBank = Bank() })
	game:OpenGuildBank()
	game:AnswerBankQueries()

	local bank = game.GP.GuildBank.Get()
	T.equal(bank.money, 1234567, "or le plus récent")
	T.equal(bank.tabs[1].by, "Thorgal Marteau", "onglet 1 : relevé local, plus récent")
	T.equal(bank.tabs[3].by, "Elaria Brume", "onglet 3 : celui du serveur, que ce personnage ne voit pas")
	local potion = game.GP.GuildBank.Totals(game.GP.GuildBank.Tabs(bank), "mana")[1]
	T.equal(potion.total, 20, "recherche : quantité de la potion")
	T.CheckClean(game)
end)

test("onglet Banque : résumé, onglet en grille, recherche, et carte du tableau de bord", function()
	local server = T.ServerData({ guildBank = {
		money = 50000, moneyAt = T.NOW - 3600, tabCount = 2, at = T.NOW - 3600,
		tabs = {
			{ index = 1, name = "Consommables", by = "Nayra Solen", at = T.NOW - 3600,
				items = { { slot = 1, id = 13444, count = 20, name = "Potion de mana majeure", link = "item:13444::::::::60:::::" } } },
			{ index = 2, name = "Composants", by = "Nayra Solen", at = T.NOW - 7200, items = { { slot = 3, id = 13444, count = 5, name = "Potion de mana majeure" } } },
		},
	} })
	local game = T.Started({ settings = T.Settings(), serverData = server })
	game.GP.ShowTab("tabBank")
	local panel = game.GP.UI.GetMainFrame().tabBank
	T.check(panel.allButton:IsShown() and panel.tabButtons[2]:IsShown() and not panel.tabButtons[3]:IsShown(), "un bouton par onglet relevé")
	T.check(tostring(panel.money._text):find("5 po", 1, true), "or affiché")
	T.check(panel.list:IsShown() and not panel.grid:IsShown(), "toute la banque : liste des objets")

	panel.tabButtons[1]:Click()
	T.check(panel.grid:IsShown() and not panel.list:IsShown(), "un onglet : la grille")
	T.equal(panel.slots[1].item.count, 20, "emplacement 1 rempli")
	T.check(panel.slots[2].item == nil, "emplacement 2 vide")

	local cards = game.GP.Home.Cards()
	local card
	for _, c in ipairs(cards) do
		if c.id == "bank" then
			card = c
		end
	end
	T.check(card and card.lines[1]:find("5 po", 1, true), "carte du tableau de bord avec l'or")
	game:Slash("banque")
	T.CheckClean(game)
end)

test("module désactivé : la banque n'est ni relevée ni affichée", function()
	local game = T.Started({ settings = T.Settings({ "bank" }), guildBank = Bank() })
	game:OpenGuildBank()
	T.equal(#game.bankQueries, 0, "aucun onglet demandé")
	T.check(game.env.GuildkeepDB.guildBanks == nil, "rien d'enregistré")
	T.check(not T.contains(T.ShowEveryTab(game), "Banque"), "pas d'onglet Banque")
	T.CheckClean(game)
end)

test("argent : po, pa, pc", function()
	local game = T.Started({ settings = T.Settings() })
	local B = game.GP.GuildBank
	T.equal(B.FormatMoney(1234567), "123 po 45 pa 67 pc", "or complet")
	T.equal(B.FormatMoney(0), "0 pc", "rien")
	T.equal(B.FormatMoney(10200), "1 po 2 pa", "sans cuivre")
end)

return tests
