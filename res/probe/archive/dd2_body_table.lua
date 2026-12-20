-- MME 体型表探针 (phase 2): 遍历 CharacterEditManager 的 BodyEdit 字典
-- 输出：reframework/data/dd2_body_table.json（只读，不改游戏状态）
--
-- 依据：
--   _BodyEditJointDB : Dict<outerKey, Dict<editHash, Dict<jointHash, JointEditData>>>
--   _BodyEditGroupDB : Dict<outerKey, Section[]>
--   _BodyEditValueClampDict / _BodyEditInfluenceMapDict : 同层字典
--   字典遍历用 IEnumerable.GetEnumerator（HigherItemStackNumber.lua 已验证）

local OUT = "dd2_body_table.json"
local STATE = "dd2_body_table_state.json"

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

local function report(stage, extra)
	extra = extra or {}
	extra.ok = false
	extra.stage = stage
	extra.at = os.date("%Y-%m-%d %H:%M:%S")
	pcall(function() json.dump_file(STATE, extra) end)
	print("[dd2_body_table] " .. tostring(stage))
end

local function ok_report(extra)
	extra = extra or {}
	extra.ok = true
	extra.stage = "ok"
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
		if not okm then break end
		if more == false then break end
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

local function dump_value(v, depth, seen)
	if v == nil then return nil end
	local tv = type(v)
	if tv == "nil" or tv == "boolean" or tv == "number" or tv == "string" then return v end

	-- sol.glm::vec3/quat 没有可用的 get_type_definition；直接按分量读。
	local comp = {}
	local has_comp = false
	for _, k in ipairs({ "x", "y", "z", "w" }) do
		local okc, c = pcall(function() return v[k] end)
		if okc and type(c) == "number" then comp[k] = c; has_comp = true end
	end
	if has_comp then return comp end

	local tn = tname(v)
	if tn == nil then
		local ok, s = pcall(tostring, v)
		return ok and s or "<unreadable>"
	end
	seen = seen or {}
	if seen[tn] == nil then seen[tn] = 0 end
	seen[tn] = seen[tn] + 1
	if seen[tn] > 2000 then return "<too-many:" .. tn .. ">" end

	if is_dict(v) then
		local out = { __type = tn, entries = {} }
		for _, kv in ipairs(dict_items(v, depth <= 0 and 100 or 1000)) do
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
		if not ok or type(n) ~= "number" then
			ok, n = pcall(function() return v:get_Count() end)
		end
		if not ok or type(n) ~= "number" then return out end
		for i = 0, math.min(n, 500) - 1 do
			local oke, e = pcall(function() return v[i] end)
			if not oke then oke, e = pcall(function() return v:get_Item(i) end) end
			if oke then out.items[#out.items + 1] = dump_value(e, depth - 1, seen) end
		end
		if n > 500 then out.truncated = n - 500 end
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

local function dump_joint(j)
	if j == nil then return nil end
	local out = {}
	for _, name in ipairs({
		"_JointNameHash", "_UpperTranslate", "_LowerTranslate",
		"_UpperRotate", "_LowerRotate", "_UpperScale", "_LowerScale",
	}) do
		local ok, v = pcall(function() return j:get_field(name) end)
		if ok and v ~= nil then out[name] = dump_value(v, 3, {}) end
	end
	return out
end

local function dump_joint_table(dict, max_edits)
	local out = {}
	for _, edit in ipairs(dict_items(dict, max_edits)) do
		local item = { edit_key = edit.key, joints = {} }
		for _, j in ipairs(dict_items(edit.value, 500)) do
			item.joints[#item.joints + 1] = { joint_key = j.key, data = dump_joint(j.value) }
		end
		out[#out + 1] = item
	end
	return out
end

local ticks, done = 0, false

re.on_application_entry("UpdateBehavior", function()
	if done then return end
	ticks = ticks + 1
	if ticks % 60 ~= 0 then return end

	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	if mgr == nil then
		if ticks >= 7200 then report("no_edit_manager") end
		return
	end

	local joint_db = mgr._BodyEditJointDB
	if joint_db == nil then
		if ticks >= 7200 then report("no_body_edit_joint_db") end
		return
	end

	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), genders = {} }

	-- 外层 key 通常是 gender / character type；逐层展开后再按 editHash -> jointHash 归档。
	for _, outer in ipairs(dict_items(joint_db, 20)) do
		local gender = { key = outer.key, edits = {} }
		for _, edit in ipairs(dict_items(outer.value, 200)) do
			local e = { edit_key = edit.key, joints = {} }
			for _, j in ipairs(dict_items(edit.value, 500)) do
				e.joints[#e.joints + 1] = { joint_key = j.key, data = dump_joint(j.value) }
			end
			gender.edits[#gender.edits + 1] = e
		end
		res.genders[#res.genders + 1] = gender
	end

	-- 分组/范围/影响图：结构可能随版本变化，整块原样 dump，之后在 C# 侧解析。
	pcall(function() res.groups = dump_value(mgr._BodyEditGroupDB, 4, {}) end)
	pcall(function() res.clamps = dump_value(mgr._BodyEditValueClampDict, 4, {}) end)
	pcall(function() res.influence = dump_value(mgr._BodyEditInfluenceMapDict, 4, {}) end)
	pcall(function() res.formula = dump_value(mgr["<BodyScaleFormula>k__BackingField"], 5, {}) end)
	pcall(function() res.weight = dump_value(mgr["<Ch000BodyWeightData>k__BackingField"], 4, {}) end)

	-- 当前 BodyEditContext（editHash -> value），用来核对哪个 key 是哪个滑块。
	pcall(function()
		local gui = sdk.get_managed_singleton("app.GuiManager")
		local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
		local model_editor = ctrl and ctrl:call("get_ModelEditor") or nil
		local preview = model_editor and model_editor:call("get_PreviewModelObj") or nil
		local body_editor = preview and preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor")) or nil
		local ctx = body_editor and body_editor._BodyEditContext or nil
		if ctx ~= nil then res.current = dump_value(ctx, 5, {}) end
	end)

	done = true
	local okdump = json.dump_file(OUT, res)
	local count = 0
	for _, g in ipairs(res.genders) do count = count + #g.edits end
	ok_report({ dumped = okdump, genders = #res.genders, edits = count })
	print("[dd2_body_table] ok genders=" .. tostring(#res.genders) .. " edits=" .. tostring(count))
end)
