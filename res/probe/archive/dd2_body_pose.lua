-- 读取编辑器当前骨骼局部 TRS + 当前 EditValues + PretenderData。
-- 用途：用当前非零滑块值反推 JointEditData 的合成公式（加性/乘性/绝对）。
-- 只读，不改游戏状态。

local OUT = "dd2_body_pose.json"
local STATE = "dd2_body_pose_state.json"
local SLIDERS = "body-sliders.json"

local function get_field(obj, name)
	local ok, v = pcall(function() return obj[name] end)
	if ok and v ~= nil then return v end
	local ok2, v2 = pcall(function() return obj:get_field(name) end)
	if ok2 then return v2 end
	return nil
end

local function tname(v)
	local ok, t = pcall(function() return v:get_type_definition():get_full_name() end)
	return ok and t or nil
end

local function comps(v)
	local out, any = {}, false
	for _, k in ipairs({ "x", "y", "z", "w" }) do
		local ok, c = pcall(function() return v[k] end)
		if ok and type(c) == "number" then out[k] = c; any = true end
	end
	if any then return out end
	return nil
end

local function dump_value(v, depth, seen)
	if v == nil then return nil end
	local tv = type(v)
	if tv == "nil" or tv == "boolean" or tv == "number" or tv == "string" then return v end
	local c = comps(v); if c then return c end
	local tn = tname(v)
	if tn == nil then return tostring(v) end
	seen = seen or {}
	seen[tn] = (seen[tn] or 0) + 1
	if seen[tn] > 500 then return "<too-many>" end
	if tn:find("Dictionary") then
		local out = { __type = tn, entries = {} }
		local ok, iter = pcall(function() return v:call("System.Collections.IEnumerable.GetEnumerator()") end)
		if ok and iter then
			for _ = 1, 1000 do
				local okm, more = pcall(function() return iter:MoveNext() end)
				if not okm or more == false then break end
				local cur; pcall(function() cur = iter._current end)
				if cur == nil then break end
				out.entries[#out.entries + 1] = { key = dump_value(cur.key, depth - 1, seen), value = dump_value(cur.value, depth - 1, seen) }
			end
		end
		return out
	end
	if tn:find("%[%]") or tn:find("List") or tn:find("System.Array") then
		local out = { __type = tn, items = {} }
		local ok, n = pcall(function() return v:get_size() end)
		if not ok or type(n) ~= "number" then ok, n = pcall(function() return v:get_Count() end) end
		if not ok or type(n) ~= "number" then return out end
		for i = 0, math.min(n, 300) - 1 do
			local oke, e = pcall(function() return v[i] end)
			if oke then out.items[#out.items + 1] = dump_value(e, depth - 1, seen) end
		end
		return out
	end
	local out = { __type = tn }
	if depth <= 0 then return out end
	local okf, fields = pcall(function() return v:get_type_definition():get_fields() end)
	if okf and fields then
		for _, f in ipairs(fields) do
			local name = "?"; pcall(function() name = f:get_name() end)
			local okv, val = pcall(function() return f:get_data(v) end)
			if okv and val ~= nil then out[name] = dump_value(val, depth - 1, seen) end
		end
	end
	return out
end

local ticks, done = 0, false
re.on_application_entry("UpdateBehavior", function()
	if done then return end
	ticks = ticks + 1
	if ticks % 60 ~= 0 then return end

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	local model_editor = ctrl and ctrl:call("get_ModelEditor") or nil
	local preview = model_editor and model_editor:call("get_PreviewModelObj") or nil
	local body_editor = preview and preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor")) or nil
	if body_editor == nil then
		if ticks >= 7200 then json.dump_file(STATE, { ok = false, stage = "no_body_editor" }) end
		return
	end

	local game_object = body_editor:get_GameObject()
	local root = game_object and game_object:get_Transform() or nil
	if root == nil then
		if ticks >= 7200 then json.dump_file(STATE, { ok = false, stage = "no_transform" }) end
		return
	end

	local defs = json.load_file(SLIDERS)
	local names, seen = {}, {}
	if defs and defs.sliders then
		for _, s in ipairs(defs.sliders) do
			for _, g in ipairs({ "M", "F" }) do
				for _, j in ipairs(s.joints and s.joints[g] or {}) do
					if j.name and not seen[j.name] then seen[j.name] = true; names[#names + 1] = j.name end
				end
			end
		end
	end

	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), bones = {}, current = nil, pretender = nil }
	for _, name in ipairs(names) do
		local okj, joint = pcall(function() return root:getJointByName(name) end)
		if okj and joint then
			local b = { name = name }
			local okp, p = pcall(function() return joint:call("get_LocalPosition") end)
			if okp and p then b.p = dump_value(p, 1, {}) end
			local okr, r = pcall(function() return joint:call("get_LocalRotation") end)
			if okr and r then b.r = dump_value(r, 1, {}) end
			local oks, s = pcall(function() return joint:call("get_LocalScale") end)
			if oks and s then b.s = dump_value(s, 1, {}) end
			res.bones[#res.bones + 1] = b
		end
	end

	local ctx = get_field(body_editor, "_BodyEditContext")
	if ctx then res.current = dump_value(ctx, 3, {}) end
	local pd = get_field(body_editor, "_PretenderData")
	if pd then res.pretender_data = dump_value(pd, 4, {}) end
	local pc = get_field(body_editor, "_PretenderContext")
	if pc then res.pretender_context = dump_value(pc, 3, {}) end

	done = true
	local okdump = json.dump_file(OUT, res)
	json.dump_file(STATE, { ok = true, bones = #res.bones, dumped = okdump, at = res.at })
	print("[dd2_body_pose] ok bones=" .. tostring(#res.bones))
end)
