-- DD2 「游戏 UI 滑块位置 → 内部值 / 比例」手动记录探针（不改内存，只读）
--
-- 干嘛的：你在游戏捏人界面里手动把滑块拖到指定刻度（比如 胸部聚拢 的 0 / 25 / 50 / 75 / 100），
-- 每到一个位置按一次 F8 记一帧。每帧把 getBodyEditValue() / getFaceEditValue() 里所有 FusionValue 的
-- `_Value`、`_Ratio` 读出来落盘，并标出相对上一帧变了哪些滑块。
-- 跑完按 F9 结束（文件每次 F8 就已写盘，F9 只是收尾状态）。
--
-- 输出：reframework/data/dd2_ui_slider_map.json
--   { at, gender, snapshots:[ { i, body:{ "<hash>": {v, r} }, face:{...}, changed:[ {hash, prev, now} ] } ] }
--   + dd2_ui_slider_map_state.json（stage=loaded / rec / done）
--
-- 用法：进捏人「详细编辑」界面（男女都行，gender 记进产物）→ Insert → Reset Scripts
--       → 拖滑块到某个刻度 → 按 F8 记一帧（左上角显示 REC n + 变了哪些 hash）
--       → 拖到下一个刻度再按 F8 … → 全部记完按 F9。

local OUT = "dd2_ui_slider_map.json"
local STATE = "dd2_ui_slider_map_state.json"

local function get_field(obj, name)
	if obj == nil then return nil end
	local ok, v = pcall(function() return obj[name] end)
	if ok and v ~= nil then return v end
	local ok2, v2 = pcall(function() return obj:get_field(name) end)
	if ok2 then return v2 end
	return nil
end

local function try_call(obj, name, ...)
	if obj == nil then return nil end
	local args = { n = select("#", ...), ... }
	local ok, v = pcall(function() return obj:call(name, table.unpack(args, 1, args.n)) end)
	return ok and v or nil
end

local function dict_items(dict, max_items)
	local out = {}
	if dict == nil then return out end
	max_items = max_items or 4000
	local ok, iter = pcall(function() return dict:call("System.Collections.IEnumerable.GetEnumerator()") end)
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
		if k == nil and v == nil then break end
		n = n + 1
		out[n] = { k = k, v = v }
	end
	return out
end

local function write_state(t)
	t.at = os.date("%Y-%m-%d %H:%M:%S")
	pcall(function() json.dump_file(STATE, t) end)
end

-- 读一份 getBodyEditValue()/getFaceEditValue()：hash(string key) -> {v=_Value, r=_Ratio}
local function read_fusion(method)
	local out = {}
	local model_editor = get_field(sdk.get_managed_singleton("app.GuiManager") or nil, "_CharaEditCtrl")
	model_editor = model_editor and try_call(model_editor, "get_ModelEditor") or nil
	if model_editor == nil then return out, "no_model_editor" end
	local dict = try_call(model_editor, method)
	if dict == nil then return out, "no_dict" end
	for _, kv in ipairs(dict_items(dict, 128)) do
		local fv = kv.v
		if fv ~= nil then
			local h = kv.k
			if type(h) ~= "number" then h = get_field(fv, "<Hash>k__BackingField") end
			if type(h) == "number" then
				local v = get_field(fv, "_Value")
				local r = get_field(fv, "_Ratio")
				if type(v) == "number" then
					out[tostring(h)] = { v = v, r = type(r) == "number" and r or nil }
				end
			end
		end
	end
	return out, nil
end

local function read_gender()
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	local model_editor = ctrl and try_call(ctrl, "get_ModelEditor") or nil
	local preview = model_editor and try_call(model_editor, "get_PreviewModelObj") or nil
	local body_edit = preview and preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor")) or nil
	if body_edit == nil and model_editor then body_edit = try_call(model_editor, "get_BodyEdit") end
	local pg = body_edit and get_field(body_edit, "_PrevGender") or nil
	local g = pg and get_field(pg, "_Value") or nil
	return type(g) == "number" and g or nil
end

-- 状态（必须在所有 re.* 注册之前声明）
local result = nil
local status_text, status_color = nil, nil
local done = false
local f8_down, f9_down = false, false
local last_body = nil

local function record()
	if result == nil then
		result = { at = os.date("%Y-%m-%d %H:%M:%S"), gender = read_gender(), snapshots = {} }
	end
	local body, berr = read_fusion("getBodyEditValue")
	local face, ferr = read_fusion("getFaceEditValue")
	local changed = {}
	if last_body ~= nil then
		for h, cur in pairs(body) do
			local prev = last_body[h]
			if prev == nil or math.abs((cur.v or 0) - (prev.v or 0)) > 0.001 then
				changed[#changed + 1] = { hash = h, prev = prev and prev.v or nil, now = cur.v }
			end
		end
	end
	last_body = body
	-- 稳定顺序输出，便于人读
	table.sort(changed, function(a, b) return a.hash < b.hash end)
	local snap = { i = #result.snapshots + 1, body = body, face = face, changed = changed }
	if berr ~= nil then snap.body_err = berr end
	if ferr ~= nil then snap.face_err = ferr end
	result.snapshots[#result.snapshots + 1] = snap
	local ok = json.dump_file(OUT, result)
	write_state({ ok = ok, stage = "rec", count = #result.snapshots })
	local parts = {}
	for i = 1, math.min(#changed, 4) do
		local c = changed[i]
		parts[#parts + 1] = string.format("%s: %s->%s", c.hash, tostring(c.prev), tostring(c.now))
	end
	status_text = string.format("REC %d  %s", #result.snapshots, #parts > 0 and table.concat(parts, "  ") or "(no change)")
	status_color = 0xff66ff66
	print("[dd2_ui_slider_map] rec " .. tostring(#result.snapshots) .. " changed=" .. tostring(#changed))
end

re.on_frame(function()
	if not done then
		local d8, d9 = false, false
		pcall(function() d8 = reframework:is_key_down(0x77) == true end)   -- F8
		pcall(function() d9 = reframework:is_key_down(0x78) == true end)   -- F9
		if d8 and not f8_down then
			local ok, err = pcall(record)
			if not ok then
				status_text = "RECORD ERROR: " .. tostring(err)
				status_color = 0xffff6666
			end
		end
		if d9 and not f9_down then
			done = true
			local n = result and #result.snapshots or 0
			write_state({ ok = result ~= nil, stage = "done", count = n })
			status_text = "DONE  " .. tostring(n) .. " snapshots"
			status_color = 0xff66ff66
		end
		f8_down, f9_down = d8, d9
	end
	if status_text then pcall(function() draw.text(status_text, 60, 80, status_color) end) end
end)

re.on_draw_ui(function()
	if not imgui then return end
	imgui.text("MME ui slider map")
	imgui.text(done and "done" or "F8 = record snapshot, F9 = finish")
	if status_text then imgui.text(status_text) end
end)

write_state({ ok = true, stage = "loaded" })
