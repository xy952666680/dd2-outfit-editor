-- MME 体型探针 #7：直接抓「游戏自己算好的」每关节编辑数据
--
-- 前六个探针都在做差分反推（设值→读骨→减基线），噪声大、还要猜规则。
-- 但游戏里本来就有一整套结构：CharacterEditManager 的
--   _BodyEditJointDB（表）+ _BodyEditValueClampDict（钳制）+ _BodyEditInfluenceMapDict（影响）
--   + BodyScaleFormula（公式）+ Ch000BodyWeightData（肌肉权重）
-- 以及捏人时真正生效的「已解算每关节数值」。这个探针把它们和类型定义一次性摊开，
-- 用来对齐：我们算出来的每骨值 vs 游戏算出来的每骨值。
--
-- 用法：站在捏人「详细编辑」界面（或城镇里，角色在场即可）→ Insert → Reset Scripts → F9
-- 输出：reframework/data/dd2_body_resolved.json

local OUT = "dd2_body_resolved.json"
local STATE = "dd2_body_resolved_state.json"

local function tname(v)
	local ok, t = pcall(function() return v:get_type_definition():get_full_name() end)
	return ok and t or nil
end

local function get_field(obj, name)
	local ok, v = pcall(function() return obj[name] end)
	if ok and v ~= nil then return v end
	local ok2, v2 = pcall(function() return obj:get_field(name) end)
	if ok2 then return v2 end
	return nil
end

local function write_state(extra)
	extra.at = os.date("%Y-%m-%d %H:%M:%S")
	pcall(function() json.dump_file(STATE, extra) end)
end

local function dict_pairs(dict, max_items)
	local out = {}
	if dict == nil then return out end
	local ok, iter = pcall(function() return dict:call("System.Collections.IEnumerable.GetEnumerator()") end)
	if not ok or iter == nil then return out end
	local n = 0
	while n < (max_items or 5000) do
		local okm, more = pcall(function() return iter:MoveNext() end)
		if not okm or more == false then break end
		local cur
		pcall(function() cur = iter._current end)
		if cur == nil then break end
		local k, v
		pcall(function() k = cur.key end)
		pcall(function() v = cur.value end)
		if k == nil and v == nil then break end
		n = n + 1
		out[n] = { k = k, v = v }
	end
	return out
end

local function is_dict(v)
	local tn = tname(v)
	return tn ~= nil and tn:find("Dictionary") ~= nil
end

local function size_of(v)
	local n
	local ok = pcall(function() n = v:get_size() end)
	if ok and type(n) == "number" then return n end
	local ok2 = pcall(function() n = v:get_Length() end)
	if ok2 and type(n) == "number" then return n end
	if is_dict(v) then return #dict_pairs(v, 400) end
	return nil
end

local function vec_of(v)
	local comp, has = {}, false
	for _, k in ipairs({ "x", "y", "z", "w" }) do
		local okc, c = pcall(function() return v[k] end)
		if okc and type(c) == "number" then comp[k] = c; has = true end
	end
	if has then return comp end
	return nil
end

-- 类型定义：字段名/类型 + 方法名（用来知道游戏提供了哪些读取入口）
local function typedef_info(full_name)
	local ok, td = pcall(function() return sdk.find_type_definition(full_name) end)
	if not ok or td == nil then return nil end
	local info = { name = full_name, fields = {}, methods = {} }
	local okf, fields = pcall(function() return td:get_fields() end)
	if okf and fields then
		for _, f in ipairs(fields) do
			local fn, ft
			pcall(function() fn = f:get_name() end)
			pcall(function() ft = f:get_type():get_full_name() end)
			if fn then info.fields[#info.fields + 1] = { n = fn, t = ft } end
		end
	end
	local okm, methods = pcall(function() return td:get_methods() end)
	if okm and methods then
		for _, m in ipairs(methods) do
			local mn, mr
			pcall(function() mn = m:get_name() end)
			pcall(function() mr = m:get_return_type():get_full_name() end)
			local ps = {}
			pcall(function()
				for _, p in ipairs(m:get_param_types() or {}) do
					ps[#ps + 1] = p:get_full_name()
				end
			end)
			if mn then info.methods[#info.methods + 1] = { n = mn, ret = mr, p = ps } end
		end
	end
	return info
end

-- 通用 deep dump：抓「每关节数值」这类结构
local function dump(v, depth, seen, budget)
	if v == nil then return nil end
	local tv = type(v)
	if tv ~= "userdata" then return v end
	local comp = vec_of(v)
	if comp then return comp end
	local tn = tname(v)
	if tn == nil then return "<no-type>" end
	seen = seen or {}
	budget = budget or { n = 0 }
	budget.n = budget.n + 1
	if budget.n > 60000 then return "<budget>" end
	local key = tn
	seen[key] = (seen[key] or 0) + 1
	if seen[key] > 3000 then return "<many:" .. tn .. ">" end

	if is_dict(v) then
		local out = { __type = tn, entries = {} }
		for _, kv in ipairs(dict_pairs(v, 400)) do
			out.entries[#out.entries + 1] = {
				k = dump(kv.k, depth - 1, seen, budget),
				v = depth > 0 and dump(kv.v, depth - 1, seen, budget) or "<depth>",
			}
		end
		return out
	end

	local n = size_of(v)
	if n ~= nil and n <= 600 then
		local out = { __type = tn, n = n, items = {} }
		for i = 0, math.min(n, 600) - 1 do
			local el
			pcall(function() el = v[i] end)
			out.items[#out.items + 1] = depth > 0 and dump(el, depth - 1, seen, budget) or "<depth>"
		end
		return out
	end

	if depth <= 0 then return "<obj:" .. tn .. ">" end
	local okf, fields = pcall(function() return v:get_type_definition():get_fields() end)
	if not okf or fields == nil then return "<no-fields:" .. tn .. ">" end
	local out = { __type = tn }
	for _, f in ipairs(fields) do
		local fn
		pcall(function() fn = f:get_name() end)
		if fn and fn ~= "value__" and not fn:find("^__") then
			local fv
			pcall(function() fv = f:get_data(v) end)
			if fv ~= nil then out[fn] = dump(fv, depth - 1, seen, budget) end
		end
	end
	return out
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function find_player()
	local cm = sdk.get_managed_singleton("app.CharacterManager")
	if cm == nil then return nil, "no_character_manager" end
	local player
	local ok = pcall(function() player = cm:call("get_Player") end)
	if (not ok or player == nil) then
		ok = pcall(function() player = cm:call("get_ManualPlayer") end)
	end
	return player, ok and nil or "no_player"
end

local function grab()
	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	if mgr == nil then return "no_edit_manager" end

	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), manager = {}, typedefs = {} }

	-- 1) Manager 上有哪些字段（看有没有「已解算」的缓存结构）
	local okf, fields = pcall(function() return mgr:get_type_definition():get_fields() end)
	if okf and fields then
		for _, f in ipairs(fields) do
			local fn, ft, fv
			pcall(function() fn = f:get_name() end)
			pcall(function() ft = f:get_type():get_full_name() end)
			pcall(function() fv = f:get_data(mgr) end)
			if fn then
				res.manager[#res.manager + 1] = {
					n = fn, t = ft,
					size = (fv ~= nil and size_of(fv)) or nil,
				}
			end
		end
	end

	-- 2) 关键类型定义（字段 + 方法），用来找游戏的读取入口
	for _, ty in ipairs({
		"app.CharacterEditManager",
		"app.BodyEditor",
		"app.BodyEditContext",
		"app.charaedit.ch000.BodyEditData",
		"app.charaedit.ch000.BodyScaleData",
		"app.charaedit.ch000.BodyWeightData",
	}) do
		local info = typedef_info(ty)
		if info then res.typedefs[ty] = info end
	end

	-- 3) 玩家身上的组件清单（找「哪个组件持有每关节已解算数值」）
	local player, perr = find_player()
	if player == nil then
		res.note = perr
	else
		res.player_type = tname(player)
		local comps = {}
		pcall(function()
			local list = player:call("getComponents")
			local n = list and list:get_size() or 0
			for i = 0, n - 1 do
				local c = list[i]
				local tn = c and tname(c)
				if tn then comps[#comps + 1] = tn end
			end
		end)
		res.player_components = comps

		-- BodyEditor 组件深挖
		local be
		pcall(function()
			be = player:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
		end)
		if be ~= nil then
			res.body_editor = dump(be, 4, {}, { n = 0 })
			-- 常见入口试一下
			res.body_editor_calls = {}
			for _, m in ipairs({ "get_BodyEdit", "get_BodyScaleData", "get_BodyEditData",
				"get_JointData", "get_BodyEditContext" }) do
				local okc, v = pcall(function() return be:call(m) end)
				res.body_editor_calls[m] = (okc and v ~= nil) and (tname(v) or type(v)) or nil
			end
		end

		-- 角色本体上的 BodyEdit
		local bobj
		pcall(function() bobj = player:call("get_BodyEdit") end)
		if bobj ~= nil then res.player_body_edit = dump(bobj, 4, {}, { n = 0 }) end
	end

	-- 4) 当前编辑值（滑块 hash → 值），用来和上面解算结果对齐
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	local model_editor = ctrl and ctrl:call("get_ModelEditor") or nil
	local preview = model_editor and model_editor:call("get_PreviewModelObj") or nil
	local body_editor = preview and preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor")) or nil
	local ctx = body_editor and get_field(body_editor, "_BodyEditContext") or nil
	if ctx ~= nil then
		res.edit_values = dump(ctx, 3, {}, { n = 0 })
	end

	local ok = json.dump_file(OUT, res)
	local nfields = #res.manager
	write_state({ ok = ok, stage = "done", manager_fields = nfields,
		comps = res.player_components and #res.player_components or 0 })
	status_text = "DONE  manager 字段 " .. tostring(nfields)
		.. " / 组件 " .. tostring(res.player_components and #res.player_components or 0)
	status_color = 0xff66ff66
	print("[dd2_body_resolved] ok manager_fields=" .. tostring(nfields))
	return nil
end

re.on_frame(function()
	if not done then
		local d9 = false
		pcall(function() d9 = reframework:is_key_down(0x78) == true end)   -- F9
		if d9 and not f9_down then armed = true end
		f9_down = d9
	end
	if status_text then
		pcall(function() draw.text(status_text, 60, 80, status_color) end)
	end
end)

re.on_draw_ui(function()
	if not imgui then return end
	imgui.text("MME body resolved (direct grab)")
	imgui.text(done and "done" or (armed and "running..." or "F9 = dump"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_body_resolved] " .. err)
	end
end)
