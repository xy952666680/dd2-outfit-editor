-- MME 探针 #9：脸部编辑表（FaceEditJointDB）+ 脸部已解算值
--
-- 背景（来自探针 #8 的实测）：
--   * 体型表 _BodyEditJointDB 只有 29 个 edit，我们 36 条滑块全对上了，没有漏
--   * 所以「脸部位置」这类头部/脸部滑块不在体型表里，属于脸部系统：
--       app.CharacterEditManager._FaceEditJointDB
--       app.CharacterEditManager._FaceEditSections
--       app.FaceEditor._ApplyEditValues  → Dictionary<editHash, FusionValue>，实测 55 条（已解算）
--       app.FaceEditContext              → 名字（FaceEditIDs 之类）
--
-- 用法：进捏人「详细编辑」→ Insert → Reset Scripts → F9
-- 输出：reframework/data/dd2_face_edit.json

local OUT = "dd2_face_edit.json"
local STATE = "dd2_face_edit_state.json"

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
	while n < (max_items or 3000) do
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
	if is_dict(v) then return #dict_pairs(v, 300) end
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
	if budget.n > 80000 then return "<budget>" end
	seen[tn] = (seen[tn] or 0) + 1
	if seen[tn] > 4000 then return "<many:" .. tn .. ">" end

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

local function typedef_names(full_name, want_methods)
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
	if want_methods then
		local okm, ms = pcall(function() return td:get_methods() end)
		if okm and ms then
			for _, m in ipairs(ms) do
				local mn, mr
				pcall(function() mn = m:get_name() end)
				pcall(function() mr = m:get_return_type():get_full_name() end)
				if mn then info.methods[#info.methods + 1] = { n = mn, ret = mr } end
			end
		end
	end
	return info
end

-- 找当前编辑器上的 FaceEditor（走 BodyEditor._CharacterBuilder 最稳）
local function find_face_editor()
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	local model_editor = ctrl and ctrl:call("get_ModelEditor") or nil
	local preview = model_editor and model_editor:call("get_PreviewModelObj") or nil
	local be = preview and preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor")) or nil
	if be == nil then return nil end
	local cb = get_field(be, "_CharacterBuilder")
	local fe = cb and get_field(cb, "<FaceEditor>k__BackingField")
	if fe ~= nil then return fe end
	-- 退一步：CharacterBuilder 自己的字段名可能没尖括号
	fe = cb and get_field(cb, "FaceEditor")
	return fe
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	if mgr == nil then return "no_edit_manager" end

	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), typedefs = {} }

	-- 1) 脸部编辑表本体：joint → edit → JointEditData（和体型表同构）
	pcall(function() res.face_joint_db = dump(mgr._FaceEditJointDB, 5, {}, { n = 0 }) end)
	pcall(function() res.face_sections = dump(mgr._FaceEditSections, 4, {}, { n = 0 }) end)
	pcall(function() res.face_clamp = dump(mgr._FaceEditValueClampDict, 4, {}, { n = 0 }) end)
	pcall(function() res.face_influence = dump(mgr._FaceEditInfluenceMapDict, 4, {}, { n = 0 }) end)
	pcall(function() res.face_formula = dump(mgr["<FaceScaleFormula>k__BackingField"], 4, {}, { n = 0 }) end)

	-- 2) 已解算的脸部编辑值（55 条）：editHash → FusionValue
	local fe = find_face_editor()
	if fe ~= nil then
		res.face_editor_type = tname(fe)
		local vals = get_field(fe, "_ApplyEditValues")
		if vals ~= nil then res.apply_edit_values = dump(vals, 3, {}, { n = 0 }) end
		local ctx = get_field(fe, "_Context")
		if ctx ~= nil then res.face_context = dump(ctx, 3, {}, { n = 0 }) end
		local fs = get_field(fe, "_FaceScale")
		if fs ~= nil then res.face_scale = dump(fs, 3, {}, { n = 0 }) end
	else
		res.face_editor_err = "not_found"
	end

	-- 3) 类型定义：名字（FaceEditIDs）与 FusionValue 结构
	for _, ty in ipairs({
		"app.FaceEditContext",
		"app.CharacterEditDefine.FusionValue",
		"app.FaceEditor",
		"app.EditTable.JointEditData",
	}) do
		local info = typedef_names(ty, true)
		if info then res.typedefs[ty] = info end
	end

	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = "done",
		face_joints = res.face_joint_db and #(res.face_joint_db.entries or {}) or 0,
		apply_values = res.apply_edit_values and #(res.apply_edit_values.entries or {}) or 0 })
	status_text = "DONE face table / 已解算 " ..
		tostring(res.apply_edit_values and #(res.apply_edit_values.entries or {}) or 0)
	status_color = 0xff66ff66
	print("[dd2_face_edit] ok")
	return nil
end

re.on_frame(function()
	if not done then
		local d9 = false
		pcall(function() d9 = reframework:is_key_down(0x78) == true end)
		if d9 and not f9_down then armed = true end
		f9_down = d9
	end
	if status_text then
		pcall(function() draw.text(status_text, 60, 80, status_color) end)
	end
end)

re.on_draw_ui(function()
	if not imgui then return end
	imgui.text("MME face edit table")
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
		print("[dd2_face_edit] " .. err)
	end
end)
