-- MME 体型编辑表探针（合并版，只按 F9 手动跑）
--
-- 目的：一次拿全「滑块 ↔ 关节 ↔ 数值」三者的对应关系，替代以前三个分开的探针
--   * 旧的 dd2_body_calib.lua   逐项置值、读骨（有呼吸噪声）
--   * 旧的 dd2_body_table.lua   只 dump 表，没有名字
--   * 旧的 dd2_body_probe.lua   只 dump 骨骼/反射面
--
-- 输出：reframework/data/dd2_body_edit_table.json
--   versions   / at / gender
--   labels[]   编辑 hash → 字段名（来自 BodyEditContext.BodyEditIDs，例如 General_Height_Height）
--   edits[]    游戏表本体：每条的 edit_hash → { joint_hash → Upper/Lower 的 S/T/R }
--   groups     分组树（含 Section 名与 hash）
--   clamps     每个关节的取值上下限
--   influence  影响图
--   formula    BodyScaleFormula
--   weight     肌肉权重
--   values[]   当前 _EditValues（hash → 当前值）
--   bones[]    预览骨骼名 + hash（能拿到就拿，用来把 joint_hash 换成名字）
--
-- 用法：站在捏人「详细编辑」界面 → Insert → Reset Scripts → 按 F9
--      跑完屏幕左上角显示 DONE，文件同时落盘。

local OUT = "dd2_body_edit_table.json"
local STATE = "dd2_body_edit_table_state.json"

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

local function dict_items(dict, max_items)
	local out = {}
	if dict == nil then return out end
	max_items = max_items or 5000
	local ok, iter = pcall(function()
		return dict:call("System.Collections.IEnumerable.GetEnumerator()")
	end)
	if not ok or iter == nil then return out end
	local n = 0
	while n < max_items do
		local okm, more = pcall(function() return iter:MoveNext() end)
		if not okm or more == false then break end
		local cur = nil
		pcall(function() cur = iter._current end)
		if cur == nil then break end
		local k, v = nil, nil
		pcall(function() k = cur.key end)
		pcall(function() v = cur.value end)
		if v == nil and k == nil then break end
		n = n + 1
		out[n] = { key = k, value = v }
	end
	return out
end

local function is_dict(v)
	local tn = tname(v)
	return tn ~= nil and tn:find("System.Collections.Generic.Dictionary") ~= nil
end

local function is_list(v)
	local tn = tname(v)
	if tn == nil then return false end
	if tn:find("System.Collections.Generic.List") then return true end
	if tn:find("%[%]") then return true end
	if tn:find("System.Array") then return true end
	return false
end

local function vec_or_quat(v)
	local comp, has = {}, false
	for _, k in ipairs({ "x", "y", "z", "w" }) do
		local okc, c = pcall(function() return v[k] end)
		if okc and type(c) == "number" then comp[k] = c; has = true end
	end
	if has then return comp end
	return nil
end

local function dump_value(v, depth, seen)
	if v == nil then return nil end
	local tv = type(v)
	if tv == "nil" or tv == "boolean" or tv == "number" or tv == "string" then return v end

	local comp = vec_or_quat(v)
	if comp then return comp end

	local tn = tname(v)
	if tn == nil then
		local ok, s = pcall(tostring, v)
		return ok and s or "<unreadable>"
	end
	seen = seen or {}
	seen[tn] = (seen[tn] or 0) + 1
	if seen[tn] > 4000 then return "<too-many:" .. tn .. ">" end

	if is_dict(v) then
		local out = { __type = tn, entries = {} }
		for _, kv in ipairs(dict_items(v, 2000)) do
			out.entries[#out.entries + 1] = {
				key = dump_value(kv.key, depth - 1, seen),
				value = dump_value(kv.value, depth - 1, seen),
			}
		end
		return out
	end

	if is_list(v) then
		local out = { __type = tn, items = {} }
		local ok, n = pcall(function() return v:get_size() end)
		if not ok or type(n) ~= "number" then ok, n = pcall(function() return v:get_Count() end) end
		if not ok or type(n) ~= "number" then return out end
		for i = 0, math.min(n, 600) - 1 do
			local oke, e = pcall(function() return v[i] end)
			if not oke then oke, e = pcall(function() return v:get_Item(i) end) end
			if oke then out.items[#out.items + 1] = dump_value(e, depth - 1, seen) end
		end
		if n > 600 then out.truncated = n - 600 end
		return out
	end

	local out = { __type = tn }
	if depth <= 0 then return out end
	local okf, fields = pcall(function() return v:get_type_definition():get_fields() end)
	if not okf or fields == nil then return out end
	for _, f in ipairs(fields) do
		local name, ft = "?", nil
		pcall(function() name = f:get_name() end)
		pcall(function() ft = f:get_type():get_full_name() end)
		local okst, is_static = pcall(function() return f:is_static() end)
		if (not okst or not is_static) and (ft == nil or not ft:find("HierarchySlider")) then
			local okv, val = pcall(function() return f:get_data(v) end)
			if okv and val ~= nil then out[name] = dump_value(val, depth - 1, seen) end
		end
	end
	return out
end

-- 骨骼树：via.Transform 用 get_Child / get_Next 遍历，名字 + 形状哈希都收
local function dump_bones(root)
	local nodes = {}
	local function walk(t, depth)
		local guard = 0
		while t ~= nil and guard < 4096 do
			guard = guard + 1
			local name, hashed = nil, nil
			pcall(function() name = t:call("get_Name") end)
			if name == nil then pcall(function() name = tostring(t) end) end
			-- 形状哈希（和表里的 joint_hash 同一套）
			pcall(function()
				local sh = t:call("get_TransformID")
				if sh ~= nil then hashed = sh end
			end)
			nodes[#nodes + 1] = { name = name, hash = hashed, depth = depth }
			local child = nil
			pcall(function() child = t:call("get_Child") end)
			if child ~= nil then walk(child, depth + 1) end
			local nxt = nil
			pcall(function() nxt = t:call("get_Next") end)
			t = nxt
			if #nodes > 3000 then return end
		end
	end
	walk(root, 0)
	return nodes
end

local function dump_joint(j)
	if j == nil then return nil end
	local out = {}
	local okf, fields = pcall(function() return j:get_type_definition():get_fields() end)
	if okf and fields then
		for _, f in ipairs(fields) do
			local name = nil
			pcall(function() name = f:get_name() end)
			if name then
				local okv, val = pcall(function() return f:get_data(j) end)
				if okv and val ~= nil then out[name] = dump_value(val, 3, {}) end
			end
		end
	end
	return out
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	if mgr == nil then return "no_edit_manager" end
	local joint_db = mgr._BodyEditJointDB
	if joint_db == nil then return "no_body_edit_joint_db" end

	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), labels = {}, edits = {}, values = {} }

	-- 1) 表本体
	for _, outer in ipairs(dict_items(joint_db, 20)) do
		local gender = { key = outer.key, edits = {} }
		for _, edit in ipairs(dict_items(outer.value, 400)) do
			local e = { edit_key = edit.key, joints = {} }
			for _, j in ipairs(dict_items(edit.value, 600)) do
				e.joints[#e.joints + 1] = { joint_key = j.key, data = dump_joint(j.value) }
			end
			gender.edits[#gender.edits + 1] = e
		end
		res.genders = res.genders or {}
		res.genders[#res.genders + 1] = gender
	end

	-- 2) 名字：BodyEditContext.BodyEditIDs 的字段名就是滑块 key（如 General_Height_Height）
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	local model_editor = ctrl and ctrl:call("get_ModelEditor") or nil
	local preview = model_editor and model_editor:call("get_PreviewModelObj") or nil
	local body_editor = preview and preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor")) or nil
	local ctx = body_editor and get_field(body_editor, "_BodyEditContext") or nil
	if ctx == nil and model_editor then
		local be = model_editor:call("get_BodyEdit")
		ctx = be and get_field(be, "_BodyEditContext") or nil
	end

	if ctx ~= nil then
		local ids = get_field(ctx, "BodyEditIDs")
		if ids and ids.get_size then
			for i = 0, ids:get_size() - 1 do
				local id = ids[i]
				if id then
					local okf, fields = pcall(function() return id:get_type_definition():get_fields() end)
					if okf and fields then
						for _, f in ipairs(fields) do
							local fn, fv = nil, nil
							pcall(function() fn = f:get_name() end)
							pcall(function() fv = f:get_data(id) end)
							if fn and type(fv) == "number" and fn ~= "value__" then
								res.labels[#res.labels + 1] = { hash = fv, label = fn }
							end
						end
					end
				end
			end
		end

		local vals = get_field(ctx, "_EditValues")
		if vals and vals.get_size then
			for i = 0, vals:get_size() - 1 do
				local ev = vals[i]
				if ev then
					local h, v = get_field(ev, "_EditKeyHash"), get_field(ev, "_Value")
					if type(h) == "number" then
						res.values[#res.values + 1] = { hash = h, value = v }
					end
				end
			end
		end
	end

	-- 3) 分组 / 范围 / 影响 / 公式 / 权重
	pcall(function() res.groups = dump_value(mgr._BodyEditGroupDB, 6, {}) end)
	pcall(function() res.clamps = dump_value(mgr._BodyEditValueClampDict, 5, {}) end)
	pcall(function() res.influence = dump_value(mgr._BodyEditInfluenceMapDict, 5, {}) end)
	pcall(function() res.formula = dump_value(mgr["<BodyScaleFormula>k__BackingField"], 6, {}) end)
	pcall(function() res.weight = dump_value(mgr["<Ch000BodyWeightData>k__BackingField"], 5, {}) end)

	-- 4) 骨骼名
	pcall(function()
		local root = preview and preview:call("getComponent(System.Type)", sdk.typeof("via.Transform")) or nil
		if root ~= nil then res.bones = dump_bones(root) end
	end)

	local ok = json.dump_file(OUT, res)
	local edits, labels = 0, #res.labels
	for _, g in ipairs(res.genders or {}) do edits = edits + #g.edits end
	write_state({ ok = ok, stage = "done", edits = edits, labels = labels,
		bones = res.bones and #res.bones or 0 })
	status_text = "DONE  表 " .. tostring(edits) .. " 条 / 名字 " .. tostring(labels)
		.. " / 骨 " .. tostring(res.bones and #res.bones or 0)
	status_color = 0xff66ff66
	print("[dd2_body_edit_table] ok edits=" .. tostring(edits) .. " labels=" .. tostring(labels))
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
	imgui.text("MME body edit table")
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
		print("[dd2_body_edit_table] " .. err)
	end
end)
