local _, GP = ...

-- Module Banque de guilde, partie données. Quand un membre ouvre la banque de
-- guilde auprès d'un banquier, l'addon lit chaque onglet qu'il a le droit de
-- voir, l'un après l'autre (le jeu n'envoie le contenu d'un onglet que sur
-- demande), puis suit les dépôts et retraits tant que la banque reste ouverte.
-- Le relevé est rangé dans GuildkeepDB.guildBanks[guilde] ; WoW l'écrit sur
-- disque au /reload ou à la déconnexion, le compagnon l'envoie au serveur, et
-- l'export le redistribue à tous les addons de la guilde (Data.lua, section
-- guildBank). Chaque onglet garde son heure de lecture : le plus récent gagne,
-- et un onglet que ce joueur ne peut pas voir reste tel qu'un autre l'a relevé.
-- Droits de vue : à chaque ouverture, l'addon note les onglets que le rang du
-- joueur peut voir (store.access[rang]) ; le serveur ne sert à chacun que les
-- onglets de son rang, et l'onglet Banque cache aussi ceux qu'un autre
-- personnage du même poste, de rang plus bas, ne doit pas voir.

GP.GuildBank = {}
local B = GP.GuildBank

B.SLOTS = 98
B.MAX_TABS = 8
B.QUERY_TIMEOUT = 3 -- secondes d'attente du contenu d'un onglet demandé
local REREAD_DELAY = 1 -- dépôts et retraits pendant que la banque est ouverte : une relecture groupée

-- Type d'interaction « banquier de guilde » (Enum.PlayerInteractionType.GuildBanker).
local function GuildBankerType()
	local types = Enum and Enum.PlayerInteractionType
	return types and types.GuildBanker or 10
end

-- Le client sait-il lire la banque de guilde ?
function B.IsSupported()
	return (GetNumGuildBankTabs and GetGuildBankTabInfo and GetGuildBankItemInfo and GetGuildBankItemLink and QueryGuildBankTab) and true or false
end

-- Relevé local de la guilde du personnage ; create = le crée s'il manque.
local function Store(create)
	local guild = GP.GetPlayerGuildName()
	if not guild or type(GuildkeepDB) ~= "table" then
		return nil
	end
	GuildkeepDB.guildBanks = type(GuildkeepDB.guildBanks) == "table" and GuildkeepDB.guildBanks or {}
	local key = GP.GuildKey(guild)
	local store = GuildkeepDB.guildBanks[key]
	if type(store) ~= "table" and create then
		store = { guild = guild, tabs = {} }
		GuildkeepDB.guildBanks[key] = store
	end
	if type(store) == "table" then
		store.tabs = type(store.tabs) == "table" and store.tabs or {}
		return store
	end
end
B.Store = Store

-- Lecture ------------------------------------------------------------------------------------

-- « |cff…|Hitem:19019::…|h[Nom]|h|r » → « item:19019::… », 19019, « Nom ».
function B.ParseLink(link)
	if type(link) ~= "string" then
		return nil
	end
	local itemString = link:match("|H(item:[^|]+)|h") or link:match("^(item:[%d:%-]+)$")
	local id = itemString and tonumber(itemString:match("^item:(%d+)"))
	if not id then
		return nil
	end
	return itemString, id, link:match("|h%[(.-)%]|h")
end

-- Contenu exact d'un onglet, tel que le client le connaît en ce moment.
function B.ReadTab(tab)
	local name, icon = GetGuildBankTabInfo(tab)
	local items = {}
	for slot = 1, B.SLOTS do
		local itemString, id, itemName = B.ParseLink(GetGuildBankItemLink(tab, slot))
		if id then
			local _, count, _, _, quality = GetGuildBankItemInfo(tab, slot)
			items[#items + 1] = {
				slot = slot, id = id, count = tonumber(count) or 1, name = itemName,
				quality = tonumber(quality), link = itemString,
			}
		end
	end
	return { index = tab, name = name, icon = icon and tostring(icon) or nil, items = items }
end

local function Signature(items)
	local parts = {}
	for _, item in ipairs(items or {}) do
		parts[#parts + 1] = ("%d:%s:%d"):format(item.slot, item.link or item.id, item.count or 1)
	end
	return table.concat(parts, ",")
end

-- Session de lecture : du moment où la banque s'ouvre à sa fermeture.
local session

local function Save(tab, reading)
	local store = Store(true)
	if not store then
		return
	end
	local me = GP.GetPlayerFullName()
	local previous = store.tabs[tab]
	reading.at = GP.NextAt(previous and previous.at)
	reading.by = me
	store.tabs[tab] = reading
	store.by = me
	session.loaded[tab] = true
	session.recorded = true
end

local QueryNext

-- Contenu reçu (ou attente écoulée) pour l'onglet demandé.
local function OnPendingData(timedOut)
	local tab = session.pending
	local reading = B.ReadTab(tab)
	local store = Store(true)
	local previous = store and store.tabs[tab]
	if #reading.items == 0 and not timedOut and previous and #(previous.items or {}) > 0 and session.retried ~= tab then
		-- Un onglet vide alors qu'il était rempli : l'événement venait peut-être d'un
		-- autre onglet (celui affiché par le jeu). On redemande une fois avant d'y croire.
		session.retried = tab
		session.attempt = session.attempt + 1
		QueryGuildBankTab(tab)
		return
	end
	-- Rien reçu dans le délai : un onglet vide n'est pas enregistré (contenu peut-être pas chargé).
	if not timedOut or #reading.items > 0 then
		Save(tab, reading)
	end
	session.pending = nil
	QueryNext()
end

function QueryNext()
	if not session then
		return
	end
	local tab = table.remove(session.queue, 1)
	if not tab then
		session.pending = nil
		GP.RefreshUI()
		return
	end
	session.pending = tab
	session.attempt = session.attempt + 1
	local attempt = session.attempt
	QueryGuildBankTab(tab)
	session.ctx:After(B.QUERY_TIMEOUT, function()
		if session and session.pending == tab and session.attempt == attempt then
			OnPendingData(true)
		end
	end)
end

local function RecordMoney(store)
	if GetGuildBankMoney and store then
		local ok, money = pcall(GetGuildBankMoney)
		if ok and tonumber(money) then
			store.money = tonumber(money)
			store.moneyAt = GP.NextAt(store.moneyAt)
		end
	end
end

-- La banque s'ouvre : nombre d'onglets, or, puis chaque onglet visible à tour de rôle.
function B.Open(ctx)
	if session or not B.IsSupported() or not GP.GateEligibility() then
		return
	end
	local store = Store(true)
	if not store then
		return
	end
	session = { ctx = ctx, queue = {}, loaded = {}, attempt = 0 }
	local count = math.min(tonumber(GetNumGuildBankTabs()) or 0, B.MAX_TABS)
	store.tabCount = count
	store.at = GP.NextAt(store.at)
	store.by = GP.GetPlayerFullName()
	RecordMoney(store)
	local viewable = {}
	for tab = 1, count do
		local _, _, isViewable = GetGuildBankTabInfo(tab)
		if isViewable then
			session.queue[#session.queue + 1] = tab
			viewable[#viewable + 1] = tab
		end
	end
	local rank = GP.GetPlayerGuildRank()
	if rank then
		store.access = type(store.access) == "table" and store.access or {}
		local previous = store.access[rank]
		store.access[rank] = { rank = rank, at = GP.NextAt(type(previous) == "table" and previous.at), tabs = viewable }
	end
	-- Onglets qui n'existent plus (moins d'onglets qu'avant).
	for index in pairs(store.tabs) do
		if type(index) ~= "number" or index > count then
			store.tabs[index] = nil
		end
	end
	QueryNext()
end

-- Dépôts et retraits pendant que la banque est ouverte : relecture des onglets déjà lus.
local function Reread()
	session.rereadPending = false
	local store = Store(true)
	if not store then
		return
	end
	local changed = false
	for tab in pairs(session.loaded) do
		local reading = B.ReadTab(tab)
		local previous = store.tabs[tab]
		if not previous or Signature(previous.items) ~= Signature(reading.items) then
			Save(tab, reading)
			changed = true
		end
	end
	if changed then
		GP.RefreshUI()
	end
end

function B.OnSlotsChanged()
	if not session then
		return
	end
	if session.pending then
		OnPendingData(false)
	elseif not session.rereadPending and next(session.loaded) then
		session.rereadPending = true
		session.ctx:After(REREAD_DELAY, function()
			if session then
				Reread()
			end
		end)
	end
end

function B.Close()
	if not session then
		return
	end
	local recorded, count = session.recorded, 0
	for _ in pairs(session.loaded) do
		count = count + 1
	end
	session = nil
	if recorded then
		GP.Chat(("banque de guilde relevée (%d onglet%s) : elle sera partagée avec la guilde après ton prochain /reload.")
			:format(count, count > 1 and "s" or ""))
	end
	GP.RefreshUI()
end

-- Relevé en cours (banque ouverte, onglets en attente) ?
function B.IsReading()
	return session ~= nil and session.pending ~= nil
end

-- Vue fusionnée : serveur + relevé local ---------------------------------------------------

local function CleanItems(items)
	local list = {}
	for _, item in pairs(type(items) == "table" and items or {}) do
		local slot, id = tonumber(type(item) == "table" and item.slot), tonumber(type(item) == "table" and item.id)
		if slot and id and slot >= 1 and slot <= B.SLOTS and id > 0 then
			list[#list + 1] = {
				slot = slot, id = id, count = tonumber(item.count) or 1, quality = tonumber(item.quality),
				name = type(item.name) == "string" and item.name or nil,
				link = type(item.link) == "string" and item.link or nil,
			}
		end
	end
	table.sort(list, function(a, b) return a.slot < b.slot end)
	return list
end

-- Un rang peut-il voir cet onglet ? Même règle que le serveur : le maître de guilde
-- voit tout ; un rang observé voit ce qu'il a vu ; sinon ce qu'un rang plus bas
-- (numéro plus grand) a pu voir ; faute d'observation, l'onglet reste caché.
-- access : { [rang] = { rank, at, tabs = { numéros } } }.
function B.CanView(rank, tab, access)
	if rank == nil then
		for r in pairs(access) do
			rank = math.max(rank or r, r)
		end
	end
	if rank == nil then
		return false
	end
	if rank == 0 then
		return true
	end
	local function Has(entry)
		for _, t in ipairs(entry.tabs or {}) do
			if tonumber(t) == tab then
				return true
			end
		end
		return false
	end
	if access[rank] then
		return Has(access[rank])
	end
	for r, entry in pairs(access) do
		if r > rank and Has(entry) then
			return true
		end
	end
	return false
end

-- Banque de la guilde affichée : { money, moneyAt, tabCount, at, hidden, tabs = { [index] = { index, name, icon, by, at, items } } }.
-- Données du serveur et relevé local réunis onglet par onglet, le plus récent gagnant ;
-- les onglets que le rang du personnage connecté ne voit pas sont retirés (hidden = leur nombre).
function B.Get()
	local view = { tabs = {}, moneyAt = 0, tabCount = 0, at = 0, hidden = 0, access = {} }
	local function takeAccess(entry)
		local rank = type(entry) == "table" and tonumber(entry.rank)
		if rank and rank >= 0 and type(entry.tabs) == "table" then
			local known = view.access[rank]
			if not known or (tonumber(entry.at) or 0) > known.at then
				view.access[rank] = { rank = rank, at = tonumber(entry.at) or 0, tabs = entry.tabs }
			end
		end
	end
	local function take(tab)
		local index = type(tab) == "table" and tonumber(tab.index)
		if not index or index < 1 or index > B.MAX_TABS then
			return
		end
		local at = tonumber(tab.at) or 0
		local known = view.tabs[index]
		if not known or at > known.at then
			view.tabs[index] = {
				index = index, at = at, items = CleanItems(tab.items),
				name = type(tab.name) == "string" and tab.name ~= "" and tab.name or ("Onglet " .. index),
				icon = tab.icon, by = type(tab.by) == "string" and tab.by or nil,
			}
		end
	end
	local function merge(source)
		if type(source) ~= "table" then
			return
		end
		for _, tab in pairs(type(source.tabs) == "table" and source.tabs or {}) do
			take(tab)
		end
		for _, entry in pairs(type(source.access) == "table" and source.access or {}) do
			takeAccess(entry)
		end
		local at = tonumber(source.at) or 0
		if at > view.at then
			view.at = at
			view.tabCount = tonumber(source.tabCount) or view.tabCount
		end
		local moneyAt = tonumber(source.moneyAt) or 0
		if tonumber(source.money) and moneyAt >= view.moneyAt then
			view.money, view.moneyAt = tonumber(source.money), moneyAt
		end
	end
	merge(GP.GetServerData().guildBank)
	merge(Store(false))
	if view.tabCount > 0 then
		for index in pairs(view.tabs) do
			if index > view.tabCount then
				view.tabs[index] = nil
			end
		end
	end
	local rank = GP.GetPlayerGuildRank()
	for index in pairs(view.tabs) do
		if not B.CanView(rank, index, view.access) then
			view.tabs[index] = nil
			view.hidden = view.hidden + 1
		end
	end
	return view
end

-- Onglets relevés, dans l'ordre.
function B.Tabs(view)
	local list = {}
	for _, tab in pairs((view or B.Get()).tabs) do
		list[#list + 1] = tab
	end
	table.sort(list, function(a, b) return a.index < b.index end)
	return list
end

-- Objets réunis par objet (toutes piles), pour un onglet ou toute la banque, filtrés par nom.
-- { id, name, quality, link, total, tabs = { { name, count } } }, par nom.
function B.Totals(tabs, search)
	local byId, list = {}, {}
	search = search and search:lower() or ""
	for _, tab in ipairs(tabs) do
		for _, item in ipairs(tab.items) do
			local name = item.name or select(1, GP.ItemInfo(item.id))
			if search == "" or name:lower():find(search, 1, true) then
				local entry = byId[item.id]
				if not entry then
					entry = { id = item.id, name = name, quality = item.quality, link = item.link, total = 0, tabs = {}, perTab = {} }
					byId[item.id] = entry
					list[#list + 1] = entry
				end
				entry.total = entry.total + item.count
				if not entry.perTab[tab.index] then
					entry.perTab[tab.index] = { name = tab.name, count = 0 }
					entry.tabs[#entry.tabs + 1] = entry.perTab[tab.index]
				end
				entry.perTab[tab.index].count = entry.perTab[tab.index].count + item.count
			end
		end
	end
	table.sort(list, function(a, b) return a.name < b.name end)
	return list
end

-- « 123 po 45 pa 6 pc »
function B.FormatMoney(copper)
	copper = math.floor(tonumber(copper) or 0)
	local gold, silver, rest = math.floor(copper / 10000), math.floor(copper / 100) % 100, copper % 100
	local parts = {}
	if gold > 0 then
		parts[#parts + 1] = gold .. " po"
	end
	if silver > 0 then
		parts[#parts + 1] = silver .. " pa"
	end
	if rest > 0 or #parts == 0 then
		parts[#parts + 1] = rest .. " pc"
	end
	return table.concat(parts, " ")
end

-- « il y a 3 h » : fraîcheur d'un relevé.
function B.Ago(at)
	local seconds = math.max(0, GP.Now() - (tonumber(at) or 0))
	if seconds < 60 then
		return "à l'instant"
	elseif seconds < 3600 then
		return ("il y a %d min"):format(math.floor(seconds / 60))
	elseif seconds < 86400 then
		return ("il y a %d h"):format(math.floor(seconds / 3600))
	end
	local days = math.floor(seconds / 86400)
	return ("il y a %d jour%s"):format(days, days > 1 and "s" or "")
end

-- Chargement du module -----------------------------------------------------------------------

GP.Modules.Define("bank", "data", function(ctx)
	ctx:Listen({ "GUILDBANKFRAME_OPENED", "GUILDBANKFRAME_CLOSED", "PLAYER_INTERACTION_MANAGER_FRAME_SHOW",
		"PLAYER_INTERACTION_MANAGER_FRAME_HIDE", "GUILDBANKBAGSLOTS_CHANGED", "GUILDBANK_UPDATE_MONEY" }, function(event, kind)
		if event == "GUILDBANKFRAME_OPENED" or (event == "PLAYER_INTERACTION_MANAGER_FRAME_SHOW" and kind == GuildBankerType()) then
			B.Open(ctx)
		elseif event == "GUILDBANKFRAME_CLOSED" or (event == "PLAYER_INTERACTION_MANAGER_FRAME_HIDE" and kind == GuildBankerType()) then
			B.Close()
		elseif event == "GUILDBANKBAGSLOTS_CHANGED" then
			B.OnSlotsChanged()
		elseif event == "GUILDBANK_UPDATE_MONEY" and session then
			RecordMoney(Store(true))
			GP.RefreshUI()
		end
	end)
end)
