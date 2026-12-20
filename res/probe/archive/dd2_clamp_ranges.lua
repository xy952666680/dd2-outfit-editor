-- MME 探针 #34：不求 FusionValue，让游戏自己夹出 Min/Max
--
-- 背景：
--   #28 用 me.getBodyEditValue() 拿到 35 条（含 _Value/_Ratio），但 #32/#33 同一调用返回 nil
--   → 该入口依赖面板状态，不能当唯一依赖。
--   ctrl 及若干子对象上的 _ApplyEditValues 也都是 nil。
--
-- 两条路并行，谁先成功用谁：
--   A) 扩大持有者候选，找 _ApplyEditValues（含 <DetailEdit> / BodyDetailEdit / TempEdit / InitEdit）
--   B) 不依赖 FusionValue：对每条 edit 设 1e6 / -1e6，读回被夹后的值 = Max / Min
--      （若读回仍是 1e6，说明 context 不夹，此路记 inconclusive）
--
-- 一律还原原值。
-- 用法：捏人界面 → Reset Scripts → F9
-- 输出：reframework/data/dd2_clamp_ranges.json

local OUT = "dd2_clamp_ranges.json"
local STATE = "dd2_clamp_ranges_state.json"

local TARGETS = {
	"Core_Torso_Chest__Depth", "Core_Torso_Waist__Depth", "Core_Torso_Bust__Distance",
	"Core_Torso_Bust__Vertical", "Core_Pelvis_Buttock__Size", "Core_Neck__0__Head_Head__Length",
	"Core_Neck__0__Head_Head__Width", "Core_Neck__0__Head_Traps__Size",
	"Arms__0__Legs_Legs_Thickness", "Arms__0__Legs_Legs_Thickness_Upper",
	"Arms__0__Legs_Legs_Thickness_Lower",
}
local BIG = 1.0e6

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

local function vec_of(obj)
	if obj == nil then return nil end
	local x, y, z, w
	pcall(function() x = obj.x; y = obj.y; z = obj.z; w = obj.w end)
	if type(x) ~= "number" then return nil end
	if type(w) == "number" then return { x, y, z, w } end
	return { x, y, z }
end

local function dict_entries(dict, max_items)
	local out = {}
	if dict == nil then return out end
	local ok, iter = pcall(function() return dict:call("System.Collections.IEnumerable.GetEnumerator()") end)
	if not ok or iter == nil then return out end
	for _ = 1, (max_items or 200) do
		local okm, more = pcall(function() return iter:MoveNext() end)
		if not okm or more == false then break end
		local cur; pcall(function() cur = iter._current end)
		if cur == nil then break end
		local k, v
		pcall(function() k = cur.key end)
		pcall(function() v = cur.value end)
		if k == nil and v == nil then break end
		out[#out + 1] = { k = k, v = v }
	end
	return out
end

local FVNAME = "<Name>k__BackingField"

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), holders = {}, by_name = {}, clamp = {} }

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl == nil then return "no_ctrl" end
	local me = get_field(ctrl, "<ModelEditor>k__BackingField") or get_field(ctrl, "ModelEditor")
	local edit = get_field(ctrl, "Edit")

	-- A) 找 _ApplyEditValues
	local holders = {
		{ "ctrl", ctrl },
		{ "ctrl.Edit", edit },
		{ "ctrl.Edit.EditCtrl", edit and get_field(edit, "EditCtrl") },
		{ "ctrl.ModelEditor", me },
		{ "ctrl.<BodyEdit>", get_field(ctrl, "<BodyEdit>k__BackingField") },
		{ "ctrl.<DetailEdit>", get_field(ctrl, "<DetailEdit>k__BackingField") },
		{ "ctrl.BodyDetailEdit", get_field(ctrl, "BodyDetailEdit") },
		{ "ctrl.TempEdit", get_field(ctrl, "TempEdit") },
		{ "ctrl.InitEdit", get_field(ctrl, "InitEdit") },
		{ "ctrl.DetailEdit", get_field(ctrl, "DetailEdit") },
	}
	local dict
	for _, h in ipairs(holders) do
		local d = h[2] and get_field(h[2], "_ApplyEditValues")
		local n
		if d ~= nil then pcall(function() n = d.Count end) end
		res.holders[#res.holders + 1] = { holder = h[1], present = (h[2] ~= nil), dict = d and tname(d) or "nil", count = n }
		if d ~= nil and dict == nil and (n == nil or n > 0) then dict = d end
	end
	-- 也试 modelEditor 的 getter
	if dict == nil and me ~= nil then
		local gb = try_call(me, "getBodyEditValue")
		if gb ~= nil then dict = gb; res.dict_from = "me.getBodyEditValue()" end
	end
	if dict ~= nil then
		for _, kv in ipairs(dict_entries(dict, 200)) do
			local nm = get_field(kv.v, FVNAME)
			if nm then
				res.by_name[nm] = {
					hash = kv.k,
					value = get_field(kv.v, "_Value"),
					ratio = get_field(kv.v, "_Ratio"),
					min_ratio = get_field(kv.v, "MinRatio"),
					max_ratio = get_field(kv.v, "MaxRatio"),
				}
			end
		end
	end
	res.dict_size = 0
	for _ in pairs(res.by_name) do res.dict_size = res.dict_size + 1 end

	-- B) 夹取法（不依赖 FusionValue）
	local be = get_field(ctrl, "<BodyEdit>k__BackingField")
	if be == nil and edit ~= nil then be = get_field(edit, "BodyEdit") end
	local ctx = (be and get_field(be, "_BodyEditContext")) or (edit and get_field(edit, "_BodyEditContext"))
		or get_field(ctrl, "_BodyEditContext")
	res.ctx_found = (ctx ~= nil)
	if ctx ~= nil then
		local function getv(hash) return try_call(ctx, "getEditValue", hash) end
		local function setv(hash, val) return try_call(ctx, "setEditValue", hash, val + 0.0) end
		for _, name in ipairs(TARGETS) do
			local rec = res.by_name[name]
			if rec == nil or rec.hash == nil then
				-- 没有 hash 映射：从 _EditValues 里按 hash 找？无法按名找 → 跳过
				res.clamp[#res.clamp + 1] = { name = name, err = "no_hash_for_name" }
			else
				local h = rec.hash
				local orig = getv(h)
				setv(h, BIG); local hi = getv(h)
				setv(h, -BIG); local lo = getv(h)
				if orig ~= nil then setv(h, orig) end
				res.clamp[#res.clamp + 1] = {
					name = name, hash = h, orig = orig, hi = hi, lo = lo,
					clamped = (hi ~= nil and math.abs(hi) < BIG * 0.5),
				}
			end
		end
	end

	local ok = json.dump_file(OUT, res)
	local clamped = 0
	for _, c in ipairs(res.clamp) do if c.clamped then clamped = clamped + 1 end end
	write_state({ ok = ok, stage = "done", dict_size = res.dict_size, ctx = res.ctx_found,
		clamped = clamped, targets = #TARGETS })
	status_text = "DONE FusionValue " .. tostring(res.dict_size) .. " 条 / 夹取成功 "
		.. tostring(clamped) .. "/" .. tostring(#TARGETS)
	status_color = 0xff66ff66
	print("[dd2_clamp_ranges] dict=" .. tostring(res.dict_size) .. " clamped=" .. tostring(clamped))
	return nil
end

re.on_frame(function()
	if not done then
		local d9 = false
		pcall(function() d9 = reframework:is_key_down(0x78) == true end)
		if d9 and not f9_down then armed = true end
		f9_down = d9
	end
	if status_text then pcall(function() draw.text(status_text, 60, 80, status_color) end) end
end)

re.on_draw_ui(function()
	if not imgui then return end
	imgui.text("MME clamp ranges")
	imgui.text(done and "done" or (armed and "running..." or "F9 = probe"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_clamp_ranges] " .. err)
	end
end)
