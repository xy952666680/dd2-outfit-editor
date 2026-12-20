-- MME 探针 #25：读每个编辑值的 FusionValue（含 Min/Max/Default）
--
-- 背景：dd2_body_hook.json 里 FusionValue 全被 dump 成 "<depth>"，字段内容从未读到；
--       之前用的 140/180/215 是本地手填的，不是游戏值。本探针只为补这一块。
--
-- 做法（不猜字段名）：
--   1) 取 app.CharacterEditDefine.FusionValue 的类型定义 → 字段名列表
--   2) 找 GUICharaEditCtrl 上的 Dictionary<uint, FusionValue>（_ApplyEditValues 等），逐条读
--   3) 同时读 _EditValues 的当前值，便于对照
--   4) 一条都没读到 → FAILED（不写空表）
--
-- 用法：捏人界面 → Reset Scripts → F9
-- 输出：reframework/data/dd2_edit_ranges.json

local OUT = "dd2_edit_ranges.json"
local STATE = "dd2_edit_ranges_state.json"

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

-- 类型字段名（不猜）
local function typedef_fields(type_name)
	local out = {}
	local ok, td = pcall(function() return sdk.find_type_definition(type_name) end)
	if not ok or td == nil then return out, "type_missing" end
	local okf, fs = pcall(function() return td:get_fields() end)
	if not okf or fs == nil then return out, "no_fields" end
	for _, f in ipairs(fs) do
		local n, t
		pcall(function() n = f:get_name() end)
		pcall(function() t = f:get_type():get_full_name() end)
		if n then out[#out + 1] = { n = n, t = t } end
	end
	return out, nil
end

-- 按字段名读一个实例：数值/字符串原样记，对象记类型
local function read_fields(obj, fields)
	local out = {}
	for _, f in ipairs(fields) do
		local v
		pcall(function() v = obj[f.n] end)
		if v == nil then pcall(function() v = obj:get_field(f.n) end) end
		if type(v) == "number" or type(v) == "string" or type(v) == "boolean" then
			out[f.n] = v
		elseif v ~= nil then
			local x, y, z = get_field(v, "x"), get_field(v, "y"), get_field(v, "z")
			if type(x) == "number" then out[f.n] = { x, y, z } else out[f.n] = tname(v) or tostring(v) end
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
	while n < (max_items or 500) do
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

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), types = {}, dicts = {} }

	local fv_fields, fverr = typedef_fields("app.CharacterEditDefine.FusionValue")
	res.types["app.CharacterEditDefine.FusionValue"] = { fields = fv_fields, err = fverr }
	local ev_fields = typedef_fields("app.CharacterEditDefine.EditValue")
	res.types["app.CharacterEditDefine.EditValue"] = { fields = ev_fields }

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	res.ctrl_type = ctrl and tname(ctrl) or nil
	if ctrl == nil then return "no_ctrl" end

	-- 找 ctrl 上所有 Dictionary 字段，逐个尝试当作 <uint, FusionValue>
	local total = 0
	local okf, fs = pcall(function() return ctrl:get_type_definition():get_fields() end)
	if okf and fs then
		for _, f in ipairs(fs) do
			local fname, ft
			pcall(function() fname = f:get_name() end)
			pcall(function() ft = f:get_type():get_full_name() end)
			if fname and ft and ft:find("FusionValue", 1, true) then
				local dict = get_field(ctrl, fname)
				local items = dict_pairs(dict, 200)
				local rec = { field = fname, type = ft, entries = {} }
				for _, kv in ipairs(items) do
					rec.entries[#rec.entries + 1] = {
						k = kv.k,
						v_type = tname(kv.v),
						v = (kv.v ~= nil and type(kv.v) ~= "string") and read_fields(kv.v, fv_fields) or nil,
					}
				end
				total = total + #rec.entries
				res.dicts[#res.dicts + 1] = rec
			end
		end
	end

	-- 当前值（对照）
	local edit = get_field(ctrl, "Edit")
	local be = edit and get_field(edit, "BodyEdit")
	local ctx = be and get_field(be, "_BodyEditContext")
	local vals = ctx and get_field(ctx, "_EditValues")
	res.current = {}
	for _, kv in ipairs(dict_pairs(vals, 500)) do
		local ev = kv.v
		if ev then
			local h = get_field(ev, "_EditKeyHash")
			if h then res.current[tostring(h)] = read_fields(ev, ev_fields) end
		end
	end

	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = (total > 0) and "done" or "no_fusion_entries",
		fusion_entries = total, current = #res.current,
		fv_fields = #fv_fields })
	if total == 0 then
		status_text = "FAILED 没读到任何 FusionValue（字段 " .. tostring(#fv_fields) .. " 个，见 json）"
		status_color = 0xffff6666
		print("[dd2_edit_ranges] FAILED fusion_entries=0")
	else
		status_text = "DONE FusionValue " .. tostring(total) .. " 条 / 当前值 " .. tostring(#res.current) .. " 条"
		status_color = 0xff66ff66
		print("[dd2_edit_ranges] ok fusion=" .. tostring(total))
	end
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
	imgui.text("MME edit ranges")
	imgui.text(done and "done" or (armed and "running..." or "F9 = dump FusionValue"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_edit_ranges] " .. err)
	end
end)
