local _, GP = ...

-- Module Banque de guilde, partie interface : onglet « Banque ». À gauche, l'or
-- de la guilde, la recherche et les onglets de la banque ; à droite, l'onglet
-- choisi tel qu'il est en jeu (grille de 98 emplacements), ou bien toute la
-- banque et les résultats d'une recherche, objet par objet avec leur quantité.

local B = GP.GuildBank
local UI = GP.UI
local COLOR, Paint, Label = UI.COLOR, UI.Paint, UI.Label

local COLUMNS, ROWS = 14, 7
local SLOT_SIZE, SLOT_GAP = 36, 2

-- Couleurs de qualité des objets (médiocre → héritage).
local QUALITY = {
	[0] = { 0.62, 0.62, 0.62 }, [1] = { 1, 1, 1 }, [2] = { 0.12, 1, 0 }, [3] = { 0, 0.44, 0.87 },
	[4] = { 0.64, 0.21, 0.93 }, [5] = { 1, 0.5, 0 }, [6] = { 0.9, 0.8, 0.5 }, [7] = { 0, 0.8, 1 },
}

local view = {
	tab = nil, -- index de l'onglet affiché ; nil = toute la banque
	search = "",
}
local panel

local function QualityColor(quality)
	return QUALITY[quality or 1] or QUALITY[1]
end

-- Lien complet d'un objet (infobulle, Maj+clic dans le chat).
local function FullLink(item)
	local name, link = GP.ItemInfo(item.id, item.name)
	if link then
		return link
	end
	local c = QualityColor(item.quality)
	return ("%s|H%s|h[%s]|h|r"):format(UI.Hex(c), item.link or ("item:" .. item.id), item.name or name)
end

local function ShowItemTooltip(owner, item, lines)
	GameTooltip:SetOwner(owner, "ANCHOR_RIGHT")
	if not pcall(GameTooltip.SetHyperlink, GameTooltip, item.link or ("item:" .. item.id)) then
		GameTooltip:SetText(item.name or ("Objet #" .. item.id), unpack(QualityColor(item.quality)))
	end
	for _, line in ipairs(lines or {}) do
		GameTooltip:AddLine(line, 1, 1, 1, true)
	end
	GameTooltip:Show()
end

local function OnItemClick(self)
	if self.item and HandleModifiedItemClick then
		HandleModifiedItemClick(FullLink(self.item))
	end
end

-- Grille d'un onglet ---------------------------------------------------------------------------

local function CreateSlot(parent, slot)
	-- Dessinée par l'addon, comme les cases d'équipement (pas d'ItemButtonTemplate sur Forever).
	local button = CreateFrame("Button", nil, parent)
	button:SetSize(SLOT_SIZE, SLOT_SIZE)
	button.border = button:CreateTexture(nil, "BACKGROUND")
	button.border:SetAllPoints()
	button.border:SetColorTexture(0.25, 0.22, 0.17, 1)
	button.icon = button:CreateTexture(nil, "ARTWORK")
	button.icon:SetPoint("TOPLEFT", 2, -2)
	button.icon:SetPoint("BOTTOMRIGHT", -2, 2)
	button.icon:SetTexCoord(0.08, 0.92, 0.08, 0.92)
	button.count = Label(button, nil, "NumberFontNormal")
	button.count:SetPoint("BOTTOMRIGHT", -3, 3)
	button.count:SetJustifyH("RIGHT")
	button:SetHighlightTexture("Interface\\Buttons\\ButtonHilight-Square", "ADD")
	button.slot = slot
	button:SetScript("OnEnter", function(self)
		if self.item then
			ShowItemTooltip(self, self.item)
		end
	end)
	button:SetScript("OnLeave", GameTooltip_Hide)
	-- Maj+clic : lien dans le chat ; Ctrl+clic : cabine d'essayage.
	button:SetScript("OnClick", OnItemClick)
	return button
end

local function UpdateSlot(button, item)
	button.item = item
	if not item then
		button.icon:SetTexture(nil)
		button.icon:Hide()
		button.count:SetText("")
		button.border:SetColorTexture(0.25, 0.22, 0.17, 1)
		return
	end
	local _, _, icon = GP.ItemInfo(item.id, item.name)
	button.icon:SetTexture(icon)
	button.icon:Show()
	button.count:SetText(item.count > 1 and tostring(item.count) or "")
	local c = QualityColor(item.quality)
	button.border:SetColorTexture(c[1], c[2], c[3], (item.quality or 1) >= 2 and 1 or 0.35)
end

-- Liste « toute la banque » / recherche ----------------------------------------------------------

local function SetupItemRow(row)
	UI.AddRowBackground(row)
	row.icon = row:CreateTexture(nil, "ARTWORK")
	row.icon:SetSize(22, 22)
	row.icon:SetPoint("LEFT", 6, 0)
	row.icon:SetTexCoord(0.08, 0.92, 0.08, 0.92)
	row.name = Label(row, nil, "GameFontHighlight")
	row.name:SetPoint("LEFT", row.icon, "RIGHT", 8, 0)
	row.name:SetWidth(240)
	row.name:SetWordWrap(false)
	row.total = Label(row, nil, "GameFontNormal")
	row.total:SetPoint("LEFT", row.name, "RIGHT", 8, 0)
	row.total:SetWidth(60)
	row.where = Label(row, nil, "GameFontHighlightSmall", COLOR.muted)
	row.where:SetPoint("LEFT", row.total, "RIGHT", 8, 0)
	row.where:SetPoint("RIGHT", -8, 0)
	row.where:SetWordWrap(false)
	row:SetScript("OnEnter", function(self)
		if self.item then
			ShowItemTooltip(self, self.item, { ("Dans la banque : %d"):format(self.quantity or 0) })
		end
	end)
	row:SetScript("OnLeave", GameTooltip_Hide)
	row:SetScript("OnClick", OnItemClick)
end

local function UpdateItemRow(row, data)
	row.item = { id = data.id, name = data.name, quality = data.quality, link = data.link }
	row.quantity = data.total
	row.stripe:SetShown(data.index % 2 == 0)
	local _, _, icon = GP.ItemInfo(data.id, data.name)
	row.icon:SetTexture(icon)
	row.name:SetText(UI.Hex(QualityColor(data.quality)) .. data.name .. "|r")
	row.total:SetText("×" .. data.total)
	local where = {}
	for _, tab in ipairs(data.tabs) do
		where[#where + 1] = ("%s : %d"):format(tab.name, tab.count)
	end
	row.where:SetText(table.concat(where, " · "))
end

-- Construction ------------------------------------------------------------------------------------

local function BuildBankTab(_, parent)
	panel = parent
	local left = CreateFrame("Frame", nil, parent)
	left:SetPoint("TOPLEFT", 8, -6)
	left:SetPoint("BOTTOMLEFT", 8, 4)
	left:SetWidth(210)

	panel.money = Label(left, nil, "GameFontNormalLarge")
	panel.money:SetPoint("TOPLEFT", 2, -2)
	panel.moneyHint = Label(left, nil, "GameFontHighlightSmall", COLOR.muted)
	panel.moneyHint:SetPoint("TOPLEFT", panel.money, "BOTTOMLEFT", 0, -4)
	panel.search = UI.CreateSearchBox(left, 200, "Chercher un objet", function(text)
		view.search = text
		GP.RefreshUI()
	end)
	panel.search:SetPoint("TOPLEFT", 4, -48)

	-- « Toute la banque » puis un bouton par onglet.
	panel.tabButtons = {}
	local function TabButton(index, previous)
		local button = UI.Toggle(left, "", function(self)
			view.tab = self.index
			GP.RefreshUI()
		end)
		button.index = index
		button:SetPoint("TOPLEFT", previous or left, previous and "BOTTOMLEFT" or "TOPLEFT", 0, previous and -2 or -76)
		button:SetPoint("RIGHT", left, "RIGHT", 0, 0)
		button.text:ClearAllPoints()
		button.text:SetPoint("LEFT", 8, 0)
		button.text:SetPoint("RIGHT", -8, 0)
		button.text:SetJustifyH("LEFT")
		button.text:SetWordWrap(false)
		return button
	end
	panel.allButton = TabButton(nil)
	local previous = panel.allButton
	for index = 1, B.MAX_TABS do
		local button = TabButton(index, previous)
		panel.tabButtons[index] = button
		previous = button
	end
	panel.hiddenTabs = Label(left, nil, "GameFontHighlightSmall", COLOR.muted)
	panel.hiddenTabs:SetPoint("BOTTOMLEFT", 2, 4)
	panel.hiddenTabs:SetPoint("RIGHT", left, "RIGHT", 0, 0)
	panel.hiddenTabs:SetJustifyH("LEFT")
	panel.hiddenTabs:SetWordWrap(true)

	local divider = parent:CreateTexture(nil, "ARTWORK")
	divider:SetColorTexture(1, 0.82, 0, 0.18)
	divider:SetWidth(1)
	divider:SetPoint("TOPLEFT", left, "TOPRIGHT", 12, 0)
	divider:SetPoint("BOTTOMLEFT", left, "BOTTOMRIGHT", 12, 0)

	local right = CreateFrame("Frame", nil, parent)
	right:SetPoint("TOPLEFT", left, "TOPRIGHT", 24, 0)
	right:SetPoint("BOTTOMRIGHT", -8, 4)
	panel.title = Label(right, nil, "GameFontNormalLarge")
	panel.title:SetPoint("TOPLEFT", 0, -2)
	panel.title:SetPoint("RIGHT", 0, 0)
	panel.title:SetWordWrap(false)
	panel.fresh = Label(right, nil, "GameFontHighlightSmall", COLOR.muted)
	panel.fresh:SetPoint("TOPLEFT", panel.title, "BOTTOMLEFT", 0, -6)
	panel.fresh:SetPoint("RIGHT", 0, 0)
	panel.fresh:SetWordWrap(false)

	-- Grille : 14 colonnes de 7 emplacements, comme la banque du jeu.
	panel.grid = CreateFrame("Frame", nil, right)
	panel.grid:SetPoint("TOPLEFT", 0, -46)
	panel.grid:SetSize(COLUMNS * (SLOT_SIZE + SLOT_GAP), ROWS * (SLOT_SIZE + SLOT_GAP))
	panel.slots = {}
	for slot = 1, B.SLOTS do
		local button = CreateSlot(panel.grid, slot)
		-- Le jeu range les emplacements par colonne : 1 à 7 dans la première, etc.
		local column, row = math.floor((slot - 1) / ROWS), (slot - 1) % ROWS
		button:SetPoint("TOPLEFT", column * (SLOT_SIZE + SLOT_GAP), -row * (SLOT_SIZE + SLOT_GAP))
		panel.slots[slot] = button
	end

	panel.list = UI.CreateScrollList(right, 26, SetupItemRow, UpdateItemRow)
	panel.list:SetPoint("TOPLEFT", 0, -46)
	panel.list:SetPoint("BOTTOMRIGHT", -18, 0)

	panel.empty = Label(right, nil, "GameFontHighlight", COLOR.muted)
	panel.empty:SetPoint("CENTER", 0, 0)
	panel.empty:SetWidth(460)
	panel.empty:SetJustifyH("CENTER")
	panel.empty:SetWordWrap(true)
end

local function RefreshBank()
	local bank = B.Get()
	local tabs = B.Tabs(bank)
	if view.tab and not bank.tabs[view.tab] then
		view.tab = nil
	end

	panel.money:SetText(bank.money and Paint(COLOR.gold, B.FormatMoney(bank.money)) or Paint(COLOR.muted, "Or : inconnu"))
	panel.moneyHint:SetText(bank.money and ("Or de la guilde · relevé %s"):format(B.Ago(bank.moneyAt)) or "Or de la guilde")

	local used = 0
	for _, tab in ipairs(tabs) do
		used = used + #tab.items
	end
	panel.allButton.text:SetText(("Toute la banque (%d)"):format(used))
	panel.allButton:GPSetSelected(view.tab == nil)
	panel.allButton:SetShown(#tabs > 0)
	for index, button in ipairs(panel.tabButtons) do
		local tab = bank.tabs[index]
		button:SetShown(tab ~= nil)
		if tab then
			button.text:SetText(("%d. %s  %s"):format(index, tab.name, Paint(COLOR.muted, ("%d/%d"):format(#tab.items, B.SLOTS))))
			button:GPSetSelected(view.tab == index)
		end
	end
	local missing = math.max(0, (bank.tabCount or 0) - #tabs)
	local plural = missing > 1 and "s" or ""
	panel.hiddenTabs:SetText(missing > 0
		and ("%d onglet%s non affiché%s : réservé%s à d'autres rangs, ou pas encore relevé%s."):format(
			missing, plural, plural, plural, plural)
		or "")

	-- Rien de relevé : on explique comment faire.
	if #tabs == 0 then
		panel.title:SetText("Banque de guilde")
		panel.fresh:SetText("")
		panel.grid:Hide()
		panel.list:Hide()
		panel.empty:Show()
		panel.empty:SetText(B.IsSupported()
			and "Personne n'a encore relevé la banque de guilde.\n\nOuvre-la auprès d'un banquier : Guildkeep note le contenu exact des onglets que tu peux voir, et toute la guilde le verra ici après ton prochain /reload."
			or "Ce client de jeu ne donne pas accès à la banque de guilde.")
		return
	end
	panel.empty:Hide()

	local searching = strtrim(view.search or "") ~= ""
	local current = view.tab and bank.tabs[view.tab]
	if current and not searching then
		panel.title:SetText(("%d. %s"):format(current.index, current.name))
		panel.fresh:SetText(("%d/%d emplacements · relevé par %s %s"):format(#current.items, B.SLOTS, current.by or "?", B.Ago(current.at)))
		local bySlot = {}
		for _, item in ipairs(current.items) do
			bySlot[item.slot] = item
		end
		for slot, button in ipairs(panel.slots) do
			UpdateSlot(button, bySlot[slot])
		end
		panel.grid:Show()
		panel.list:Hide()
		return
	end

	-- Toute la banque, ou une recherche (dans l'onglet choisi, ou partout).
	local scope = current and { current } or tabs
	local items = B.Totals(scope, strtrim(view.search or ""))
	for i, item in ipairs(items) do
		item.index = i
	end
	local latest = tabs[1]
	for _, tab in ipairs(tabs) do
		if tab.at > latest.at then
			latest = tab
		end
	end
	panel.title:SetText(searching and ("Recherche « %s »%s"):format(strtrim(view.search), current and (" · " .. current.name) or "")
		or "Toute la banque")
	panel.fresh:SetText(("%d objet%s différent%s · dernier relevé par %s %s"):format(#items, #items > 1 and "s" or "",
		#items > 1 and "s" or "", latest.by or "?", B.Ago(latest.at)))
	panel.list:GPSetItems(items)
	panel.grid:Hide()
	panel.list:Show()
	if #items == 0 then
		panel.empty:SetText(searching and "Aucun objet de ce nom dans la banque." or "La banque est vide.")
		panel.empty:Show()
	end
end

-- Carte du tableau de bord : l'or et la fraîcheur du dernier relevé.
local function HomeCard(cards)
	local bank = B.Get()
	local tabs = B.Tabs(bank)
	if #tabs == 0 and not bank.money then
		return
	end
	local used, latest = 0, nil
	for _, tab in ipairs(tabs) do
		used = used + #tab.items
		if not latest or tab.at > latest.at then
			latest = tab
		end
	end
	local lines = {}
	if bank.money then
		lines[#lines + 1] = "Or : " .. Paint(COLOR.gold, B.FormatMoney(bank.money))
	end
	lines[#lines + 1] = ("%d emplacement%s occupé%s dans %d onglet%s"):format(used, used > 1 and "s" or "", used > 1 and "s" or "",
		#tabs, #tabs > 1 and "s" or "")
	if latest then
		lines[#lines + 1] = ("Relevée par %s %s"):format(latest.by or "?", B.Ago(latest.at))
	end
	cards[#cards + 1] = { id = "bank", order = 65, title = "Banque de guilde", tab = "tabBank", lines = lines }
end

GP.Modules.Define("bank", "ui", function(ctx)
	ctx:On("HOME_CARDS", HomeCard)
	ctx:Tutorial("bank", {
		tab = "tabBank",
		title = "Banque de guilde",
		steps = {
			{ title = "La banque de guilde", text = "Le contenu de la banque de guilde, sans aller voir un banquier. Dès qu'un membre avec Guildkeep ouvre la banque en jeu, l'addon note le contenu exact des onglets qu'il peut voir ; après son /reload, toute la guilde le voit ici et sur Discord." },
			{ target = function() return panel and panel.money end, title = "L'or de la guilde",
				text = "L'or de la banque au dernier relevé, et quand il a été relevé." },
			{ target = function() return panel and panel.search end, title = "Chercher un objet",
				text = "Une partie du nom : les objets de toute la banque (ou de l'onglet choisi) qui correspondent, avec leur quantité par onglet." },
			{ target = function() return panel and panel.allButton end, title = "Toute la banque",
				text = "Tous les objets de la banque, toutes piles réunies, avec la quantité dans chaque onglet.",
				hint = "Visible dès qu'un onglet a été relevé." },
			{ target = function() return panel and panel.tabButtons and panel.tabButtons[1] end, title = "Les onglets",
				text = "Un bouton par onglet relevé, avec le nombre d'emplacements occupés sur 98. Tu ne vois que les onglets que ton rang peut voir en jeu ; un onglet que personne n'a encore relevé n'apparaît pas.",
				hint = "Ouvre la banque en jeu pour relever ses onglets." },
			{ target = function() return panel and panel.grid end, title = "Le contenu de l'onglet",
				text = "L'onglet tel qu'il est en jeu, emplacement par emplacement. Survole un objet pour son infobulle ; Maj+clic le met dans le chat.",
				hint = "Choisis d'abord un onglet." },
			{ target = function() return panel and panel.fresh end, title = "Fraîcheur",
				text = "Qui a relevé l'onglet et quand. Pour le mettre à jour, il suffit d'ouvrir la banque en jeu puis de faire /reload : le compagnon le partage avec toute la guilde." },
		},
	})
	ctx:Slash({ "banque", "bank" }, function()
		GP.ShowTab("tabBank")
	end)
	ctx:AddTab({
		label = "Banque",
		key = "tabBank",
		order = 75,
		build = BuildBankTab,
		refresh = RefreshBank,
	})
end)
