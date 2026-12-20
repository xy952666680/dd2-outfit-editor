-- MME 探针 #24：两次 collect 做差 —— 「edit 值 → 公式组缩放」的映射
--
-- 依据：
--   app.BodyScaleFormula.collect(via.GameObject) -> Dictionary<BodyScaleKey, via.vec3>（探针 #22/#23）
--   39 个 BodyScaleKey 正好对应 39 个公式组，名字可从 app.CharacterEditDefine.BodyScaleKey 字段读
--
-- 流程（都在捏人界面，同一角色同一会话）：
--   第 1 次 F9 → 记下 A：39 组 vec3 + 当前全部 EditValues
--   拖身高滑块（180 → 215）
--   第 2 次 F9 → 记下 B，输出 A/B/逐组比值
--
-- 输出：reframework/data/dd2_scale_delta.json
-- 屏幕上会显示当前阶段；两次都要按 F9。

local OUT = "dd2_scale_delta.json"
local STATE = "dd2_scale_delta_state.json"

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

local function key_names()
	local out = {}
	local ok, td = pcall(function() return sdk.find_type_definition("app.CharacterEditDefine.BodyScaleKey") end)
	if ok and td then
		local okf, fs = pcall(function() return td:get_fields() end)
		if okf and fs then
			for _, f in ipairs(fs) do
				local n, v
				pcall(function() n = f:get_name() end)
				pcall(function() v = f:get_data(nil) end)
				if n and type(v) == "number" then out[tostring(v)] = n end
			end
		end
	end
	return out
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

-- 全部编辑值：hash → value
local function edit_values(be)
	local out = {}
	if be == nil then return out end
	local ctx = get_field(be, "_BodyEditContext")
	local vals = ctx and get_field(ctx, "_EditValues")
	if not (vals and vals.get_size) then return out end
	for i = 0, vals:get_size() - 1 do
		local ev; pcall(function() ev = vals[i] end)
		if ev then
			local h = get_field(ev, "_EditKeyHash")
			local v = get_field(ev, "_Value")
			if h and v then out[tostring(h)] = v end
		end
	end
	return out
end

local function snapshot(formula, go, names, be)
	local rec = { at = os.date("%Y-%m-%d %H:%M:%S"), entries = {}, values = edit_values(be) }
	local d = try_call(formula, "collect", go)
	for _, kv in ipairs(dict_pairs(d, 400)) do
		local x, y, z = get_field(kv.v, "x"), get_field(kv.v, "y"), get_field(kv.v, "z")
		rec.entries[#rec.entries + 1] = {
			key = kv.k,
			name = (type(kv.k) == "number") and names[tostring(kv.k)] or nil,
			v = (type(x) == "number") and { x, y, z } or nil,
		}
	end
	return rec
end

local stage = 0            -- 0=等 A，1=已 A 等 B，2=完成
local armed = false
local A, B = nil, nil
local status_text, status_color = nil, 0xffffff66
local f9_down = false

local function grab()
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl == nil then return "no_ctrl" end
	local me = get_field(ctrl, "<ModelEditor>k__BackingField") or get_field(ctrl, "ModelEditor")
	local go = me and try_call(me, "get_PreviewModelObj")
	if go == nil then return "no_preview_model" end
	local edit = get_field(ctrl, "Edit")
	local be = edit and get_field(edit, "BodyEdit")
	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	local formula = mgr and get_field(mgr, "<BodyScaleFormula>k__BackingField")
	if formula == nil then return "no_formula" end

	local names = key_names()
	if stage == 0 then
		A = snapshot(formula, go, names, be)
		stage = 1
		status_text = "A 已记录（" .. tostring(#A.entries) .. " 组）→ 拖身高滑块，再按 F9"
		status_color = 0xffffff66
		write_state({ ok = true, stage = "A_captured", groups = #A.entries })
		print("[dd2_scale_delta] A captured groups=" .. tostring(#A.entries))
		return nil
	end

	B = snapshot(formula, go, names, be)
	stage = 2
	local res = { a = A, b = B, diff = {} }
	local map = {}
	for _, e in ipairs(B.entries) do map[tostring(e.key)] = e end
	for _, ea in ipairs(A.entries) do
		local eb = map[tostring(ea.key)]
		if eb and ea.v and eb.v then
			res.diff[#res.diff + 1] = {
				key = ea.key, name = ea.name,
				a = ea.v, b = eb.v,
				ratio = { eb.v[1] / ea.v[1], eb.v[2] / ea.v[2], eb.v[3] / ea.v[3] },
			}
		end
	end
	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = "done", groups = #res.diff })
	status_text = "DONE 组 " .. tostring(#res.diff) .. " → " .. OUT
	status_color = 0xff66ff66
	print("[dd2_scale_delta] done groups=" .. tostring(#res.diff))
	return nil
end

re.on_frame(function()
	local d9 = false
	pcall(function() d9 = reframework:is_key_down(0x78) == true end)
	if d9 and not f9_down and stage < 2 then armed = true end
	f9_down = d9
	if status_text then
		pcall(function() draw.text(status_text, 60, 80, status_color) end)
	end
end)

re.on_draw_ui(function()
	if not imgui then return end
	imgui.text("MME scale delta")
	imgui.text(stage == 0 and "F9 #1 = 记 A（当前状态）" or (stage == 1 and "拖滑块后 F9 #2 = 记 B" or "done"))
end)

re.on_application_entry("UpdateBehavior", function()
	if not armed or stage >= 2 then return end
	armed = false
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_scale_delta] " .. err)
	end
end)
