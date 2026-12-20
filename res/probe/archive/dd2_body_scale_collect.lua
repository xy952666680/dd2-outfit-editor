-- MME 探针 #23：调用 app.BodyScaleFormula.collect(GameObject) 拿引擎算出的 BodyScaleKey → vec3
--
-- 依据（探针 #22 的接口清单，app.BodyScaleFormula 只有这一个方法）：
--   collect(via.GameObject) -> Dictionary<app.CharacterEditDefine.BodyScaleKey, via.vec3>
--
-- 做三件事：
--   1) 对玩家角色 GameObject 调 collect，dump 返回表的每一条（key + vec3）
--   2) 对捏人预览 GameObject 也调一次（如果能拿到），两份对照
--   3) dump app.CharacterEditDefine.BodyScaleKey 的字段名（把 key 变成可读名字）
--
-- 用法：大世界或捏人都行 → Reset Scripts → F9
-- 输出：reframework/data/dd2_body_scale_collect.json

local OUT = "dd2_body_scale_collect.json"
local STATE = "dd2_body_scale_collect_state.json"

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

local unpack = table.unpack or unpack
local function try_call(obj, name, ...)
	local args = { ... }
	local n = select("#", ...)
	local ok, v = pcall(function() return obj:call(name, unpack(args, 1, n)) end)
	if ok then return v end
	return nil
end

local function dict_pairs(dict, max_items)
	local out = {}
	if dict == nil then return out end
	local ok, iter = pcall(function() return dict:call("System.Collections.IEnumerable.GetEnumerator()") end)
	if not ok or iter == nil then return out end
	local n = 0
	while n < (max_items or 400) do
		local okm, more = pcall(function() return iter:MoveNext() end)
		if not okm or more == false then break end
		local cur; pcall(function() cur = iter._current end)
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

-- BodyScaleKey 的字段名（把数字 key 变成可读）
local function key_names()
	local out = {}
	local ok, td = pcall(function() return sdk.find_type_definition("app.CharacterEditDefine.BodyScaleKey") end)
	if not ok or td == nil then return out, "type_missing" end
	local okf, fs = pcall(function() return td:get_fields() end)
	if okf and fs then
		for _, f in ipairs(fs) do
			local n, v
			pcall(function() n = f:get_name() end)
			pcall(function() v = f:get_data(nil) end)
			if n and type(v) == "number" then out[tostring(v)] = n end
		end
	end
	return out, nil
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function collect_from(formula, go, label, names, res)
	if go == nil then
		res.targets[#res.targets + 1] = { label = label, missing = true }
		return
	end
	local rec = { label = label, go_name = try_call(go, "get_Name"), entries = {} }
	local d = try_call(formula, "collect", go)
	rec.ret_type = d and tname(d) or nil
	for _, kv in ipairs(dict_pairs(d, 400)) do
		local kname = nil
		if type(kv.k) == "number" then kname = names[tostring(kv.k)] end
		local x, y, z = get_field(kv.v, "x"), get_field(kv.v, "y"), get_field(kv.v, "z")
		rec.entries[#rec.entries + 1] = {
			key = kv.k, key_name = kname,
			v = (type(x) == "number") and { x, y, z } or tostring(kv.v),
		}
	end
	res.targets[#res.targets + 1] = rec
end

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), targets = {} }
	local names, kerr = key_names()
	res.key_names = names
	res.key_names_err = kerr

	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	local formula = mgr and get_field(mgr, "<BodyScaleFormula>k__BackingField")
	res.formula_type = formula and tname(formula) or nil
	if formula == nil then return "no_formula" end

	-- 玩家角色
	local cm = sdk.get_managed_singleton("app.CharacterManager")
	local player = cm and (try_call(cm, "get_Player") or try_call(cm, "get_ManualPlayer"))
	if player ~= nil then
		collect_from(formula, player, "player", names, res)
		-- 玩家身上的编辑值（确认当前身高）
		local vals
		local vals2 = try_call(cm, "getBodyEditValues")
		if vals2 == nil then
			local ectx = get_field(player, "_BodyEditContext")
			vals = ectx and get_field(ectx, "_EditValues")
		end
	end

	-- 捏人预览
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl ~= nil then
		local me = get_field(ctrl, "<ModelEditor>k__BackingField") or get_field(ctrl, "ModelEditor")
		local prev = me and try_call(me, "get_PreviewModelObj")
		if prev ~= nil then collect_from(formula, prev, "creator_preview", names, res) end
	end

	local ok = json.dump_file(OUT, res)
	local counts = {}
	for _, t in ipairs(res.targets) do counts[#counts+1] = t.label .. "=" .. tostring(#(t.entries or {})) end
	write_state({ ok = ok, stage = "done", keys = #names, targets = table.concat(counts, ",") })
	status_text = "DONE " .. table.concat(counts, " / ")
	status_color = 0xff66ff66
	print("[dd2_body_scale_collect] " .. table.concat(counts, " "))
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
	imgui.text("MME body scale collect")
	imgui.text(done and "done" or (armed and "running..." or "F9 = collect"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_body_scale_collect] " .. err)
	end
end)
