-- MME 探针 #26：按名字直取 ctrl._ApplyEditValues（Dictionary<uint, FusionValue>），逐 hash 读 Min/Max/Default
--
-- 依据（探针 #25 的类型清单 + creator_where 的字段表）：
--   app.CharacterEditDefine.FusionValue 字段 18 个：
--     MinValue / MaxValue / DefaultValue / MinRatio / MaxRatio / DefaultRatio /
--     _Value / _Ratio / RawValue / RawRatio / ParentValue / ParentRatio /
--     <Name>k__BackingField / <DisplayName>k__BackingField / <Hash>k__BackingField / <Children>k__BackingField
--   ctrl(GUICharaEditCtrl)._ApplyEditValues : Dictionary<UInt32, app.CharacterEditDefine.FusionValue>
--
-- 做法：不从字段里“找”字典（#25 那样失败了），而是按名字取；hash 来自 _EditValues；
--       取不到就换候选持有者（ctrl / ctrl.Edit / ctrl.ModelEditor / ctrl.EditCtrl）。
--       一条都没读到 → FAILED。
--
-- 用法：捏人界面 → Reset Scripts → F9
-- 输出：reframework/data/dd2_edit_ranges2.json

local OUT = "dd2_edit_ranges2.json"
local STATE = "dd2_edit_ranges2_state.json"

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

-- FusionValue 的字段（探针 #25 读到的，共 18 个）
local FV = {
	"MinValue", "MaxValue", "DefaultValue", "MinRatio", "MaxRatio", "DefaultRatio",
	"_Value", "_Ratio", "RawValue", "RawRatio", "ParentValue", "ParentRatio",
	"<Name>k__BackingField", "<DisplayName>k__BackingField", "<Hash>k__BackingField",
}

local function read_fv(fv)
	local out = {}
	if fv == nil then return out end
	for _, n in ipairs(FV) do
		local v
		pcall(function() v = fv[n] end)
		if v == nil then pcall(function() v = fv:get_field(n) end) end
		if type(v) == "number" or type(v) == "string" then out[n] = v end
	end
	return out
end

local function array_items(arr, max_n)
	local out = {}
	if arr == nil then return out end
	local okc, cnt = pcall(function() return arr:get_size() end)
	if not okc or cnt == nil then pcall(function() cnt = arr:get_Count() end) end
	if cnt == nil then return out end
	for i = 0, math.min(cnt, max_n or 200) - 1 do
		local v; pcall(function() v = arr[i] end)
		if v ~= nil then out[#out + 1] = v end
	end
	return out, cnt
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), holders_tried = {}, entries = {} }

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl == nil then return "no_ctrl" end
	res.ctrl_type = tname(ctrl)

	-- 当前 35 个 edit 的 hash 与值
	local edit = get_field(ctrl, "Edit")
	local be = (edit and get_field(edit, "BodyEdit")) or get_field(ctrl, "<BodyEdit>k__BackingField")
	local ctx = be and get_field(be, "_BodyEditContext")
	local vals = (ctx and get_field(ctx, "_EditValues")) or get_field(ctrl, "_EditValues")
	local evs = array_items(vals, 200)
	res.edit_values = {}
	local hashes = {}
	for _, ev in ipairs(evs) do
		local h, v = get_field(ev, "_EditKeyHash"), get_field(ev, "_Value")
		if h then
			hashes[#hashes + 1] = h
			res.edit_values[tostring(h)] = v
		end
	end
	res.edit_value_count = #hashes
	if #hashes == 0 then return "no_edit_values" end

	-- 候选持有者
	local me = get_field(ctrl, "<ModelEditor>k__BackingField")
	local holders = {
		{ label = "ctrl", obj = ctrl },
		{ label = "ctrl.Edit", obj = edit },
		{ label = "ctrl.ModelEditor", obj = me },
		{ label = "ctrl.EditCtrl", obj = edit and get_field(edit, "EditCtrl") },
		{ label = "ctrl.<BodyEdit>", obj = get_field(ctrl, "<BodyEdit>k__BackingField") },
	}

	for _, h in ipairs(holders) do
		if h.obj == nil then
			res.holders_tried[#res.holders_tried + 1] = { holder = h.label, dict = "nil" }
		else
			local dict = get_field(h.obj, "_ApplyEditValues")
			local cnt
			if dict ~= nil then pcall(function() cnt = dict.Count end) end
			res.holders_tried[#res.holders_tried + 1] = { holder = h.label, dict = dict and tname(dict) or "nil", count = cnt }
			if dict ~= nil and #res.entries == 0 then
				for _, hash in ipairs(hashes) do
					local fv = try_call(dict, "get_Item", hash)
					if fv ~= nil then
						local rec = read_fv(fv)
						rec.hash_from_edit_values = hash
						rec.fv_type = tname(fv)
						res.entries[#res.entries + 1] = rec
					end
				end
			end
		end
	end

	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = (#res.entries > 0) and "done" or "no_entries",
		entries = #res.entries, edit_values = #hashes })
	if #res.entries == 0 then
		status_text = "FAILED _ApplyEditValues 里一条 FusionValue 都没取到（见 json 的 holders_tried）"
		status_color = 0xffff6666
		print("[dd2_edit_ranges2] FAILED entries=0")
	else
		status_text = "DONE FusionValue " .. tostring(#res.entries) .. " 条（含 Min/Max/Default）"
		status_color = 0xff66ff66
		print("[dd2_edit_ranges2] ok entries=" .. tostring(#res.entries))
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
	imgui.text("MME edit ranges v2")
	imgui.text(done and "done" or (armed and "running..." or "F9 = read _ApplyEditValues"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_edit_ranges2] " .. err)
	end
end)
