-- « Signaler un bug » : un champ texte, le ticket rangé pour le compagnon avec
-- le journal de l'addon, jamais plus de 7 jours de journal.

local T = require("helpers")
local tests = {}
local function test(name, fn)
	tests[#tests + 1] = { name = name, fn = fn }
end

test("le bouton ouvre un champ texte ; Envoyer range le ticket avec le journal, puis propose /reload", function()
	local game = T.Started()
	game.GP.ToggleMainFrame()
	local frame = game.GP.UI.GetMainFrame()
	T.check(frame.bugButton, "bouton « Signaler un bug » dans le pied de fenêtre")
	frame.bugButton:Click()
	local dialog = game.GP.UI.TextDialog()
	T.check(dialog:IsShown(), "fenêtre ouverte")

	dialog.actionButton:Click()
	T.equal(#game.env.GuildkeepDB.bugReports, 0, "rien d'enregistré sans texte")

	dialog.editBox:SetText("La liste des commandes reste vide")
	dialog.actionButton:Click()
	local report = game.env.GuildkeepDB.bugReports[1]
	T.check(report, "ticket enregistré")
	T.equal(report.text, "La liste des commandes reste vide")
	T.equal(report.character, "Thorgal Marteau")
	T.equal(report.guild, "FORMER HOPE")
	T.check(report.id and report.id ~= "", "identifiant pour ne l'envoyer qu'une fois")
	T.check(#report.log > 0, "journal de l'addon joint")
	T.check(report.log[1]:match("^%d%d%d%d%-%d%d%-%d%d "), "chaque ligne commence par sa date")

	dialog.actionButton:Click()
	T.check(game.reloaded, "second clic : /reload, pour que le compagnon l'envoie")
	T.CheckClean(game)
end)

test("/gkeep bug <texte> enregistre directement ; /gkeep bug ouvre la fenêtre", function()
	local game = T.Started()
	game:Slash("bug Plantage en ouvrant l'onglet Métiers")
	T.equal(game.env.GuildkeepDB.bugReports[1].text, "Plantage en ouvrant l'onglet Métiers")
	game:Slash("bug")
	T.check(game.GP.UI.TextDialog():IsShown(), "fenêtre ouverte")
	T.CheckClean(game)
end)

test("le journal ne garde que 7 jours, et les vieux tickets sont oubliés au bout de 30 jours", function()
	local old = os.date("%Y-%m-%d %H:%M:%S", os.time() - 10 * 86400)
	local recent = os.date("%Y-%m-%d %H:%M:%S", os.time() - 2 * 86400)
	local game = T.Started({ db = {
		log = { old .. " vieux message", recent .. " message récent" },
		bugReports = {
			{ id = "ancien", text = "x", at = T.NOW - 40 * 86400 },
			{ id = "recent", text = "y", at = T.NOW - 86400 },
		},
	} })
	local log = game.env.GuildkeepDB.log
	T.check(not T.find(log, "vieux message"), "plus de 7 jours : retiré")
	T.check(T.find(log, "message récent"), "récent : gardé")
	T.equal(#game.env.GuildkeepDB.bugReports, 1, "ticket de plus de 30 jours oublié")
	T.equal(game.env.GuildkeepDB.bugReports[1].id, "recent")
	T.CheckClean(game)
end)

return tests
