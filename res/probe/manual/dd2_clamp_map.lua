-- DD2 「UI 数值 ↔ 内部值」换算验证探针（手动、会改内存；只按 F9 跑）
--
-- 要验证的事：带 `clamp` 的滑块（如女胸围 BodyEditValueClamp Range(-30,60)）在游戏里
-- 内部值怎么映射到 FusionValue._Value（UI 滑条位置，±100）：
--   假设 A（默认点分段）：内部 -30 ↔ _Value -100、0 ↔ 0、+60 ↔ +100、30 ↔ +50、-15 ↔ -50
--   假设 B（整段线性）：  内部 -30 ↔ -100、0 ↔ -33.3、+30 ↔ +33.3、+60 ↔ +100
-- 做法：直接用 setEditValue 把若干内部值设上去 → 等 SETTLE 帧 → 读 getBodyEditValue()
--       里那条 FusionValue 的 _Value / _Ratio 与其它字段，落盘按「请求值 → 读回」对照。
--
-- 输出：reframework/data/dd2_clamp_map.json
--   { at, gender, consts{EditVal*/Height*}, cases:[ { hash, name, steps:[ { set, found, fusion:"{...}" } ] } ] }
--   + dd2_clamp_map_state.json（外部靠它判完成）
--
-- 用法：进捏人「详细编辑」界面（女/男都行，gender 会记进产物）→ Insert → Reset Scripts
--       → F9 开始（跑十几秒，屏幕出 DONE）→ F10 可中止并还原原值。跑完脚本自己把原值写回。

local OUT = "dd2_clamp_map.json"
local STATE = "dd2_clamp_map_state.json"
local SETTLE = 16      -- 设值后等多少帧再读 fusion（measure 探针等 24；这里只读标量，16 足够）

-- 测试目标：hash（= body-sliders.json 的 hash）/ 名字 / 内部值档
local CASES = {
	{ hash = 1673052757, name = "Core_Torso_Bust__Size",   values = { -100, -80, -50, -30, -15, 0, 15, 30, 45, 60, 73, 100, 110 } },
	{ hash = 2127619803, name = "Core_Torso_Waist__Width", values = { -100, -75, -50, 0, 50, 100, 175 } },
	{ hash = 932575279,  name = "Arms__0__Legs_Arms_Length", values = { -100, -80, 0, 100, 120 } },
	{ hash = 2908557143, name = "Core_Torso_Chest__Width", values = { -100, -50, 0, 50, 100 } },
	{ hash = 2846328871, name = "Core_Torso_Bust__Distance", values = { -100, -50, 0, 50, 100 } },
	{ hash = 1497737450, name = "General_Height_Height",   values = { 140, 160, 180, 200, 215 } },
}

local FUSION_FIELDS = {
	"_Value", "_Ratio", "DefaultRatio", "MinRatio", "MaxRatio",
	"RawValue", "RawRatio", "DefaultValue", "MinValue", "MaxValue", "ParentValue", "ParentRatio", "LastRatio",
	"<RawValue>k__BackingField", "<RawRatio>k__BackingField",
	"<DefaultValue>k__BackingField", "<MinValue>k__BackingField", "<MaxValue>k__BackingField",
	"<ParentValue>k__BackingField", "<ParentRatio>k__BackingField", "<LastRatio>k__BackingField",
}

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

local function tname(v)
	if v == nil then return nil end
	local ok, t = pcall(function() return v:get_type_definition():get_full_name() end)
	return ok and t or nil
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

local function static_numbers(full_name)
	local out = {}
	local ok, td = pcall(function() return sdk.find_type_definition(full_name) end)
	if not ok or td == nil then return out end
	local okf, fs = pcall(function() return td:get_fields() end)
	if not okf or fs == nil then return out end
	for _, f in ipairs(fs) do
		local fn, fv = nil, nil
		pcall(function() fn = f:get_name() end)
		pcall(function() fv = f:get_data(nil) end)
		if fn and type(fv) == "number" then out[fn] = fv end
	end
	return out
end

-- ---------------------------------------------------------------------------
-- 状态（必须在所有 re.* 注册之前声明）
-- ---------------------------------------------------------------------------

local state = { phase = "idle", ci = 1, vi = 0, wait = 0 }   -- Lua 数组 1 起：ci 从 1 开始
local body_edit, ctx, model_editor = nil, nil, nil
local original = {}          -- hash -> 原值
local result = nil
local status_text, status_color = nil, nil
local armed, done = false, false
local f9_down, f10_down = false, false
local fusion_missing = 0
local steps_done = 0

local function setting(hash, value)
	if body_edit then
		pcall(function() body_edit:call("setEditValue(app.BodyEditID, System.Single, System.Boolean)", hash, value + 0.0, true) end)
	end
	if ctx then
		pcall(function() ctx:call("setEditValue(app.BodyEditID, System.Single, System.Boolean)", hash, value + 0.0, true) end)
	end
end

local function restore()
	local n = 0
	for h, v in pairs(original) do
		setting(h, v)
		n = n + 1
	end
	if body_edit then
		local pret = get_field(body_edit, "_PretenderContext")
		pcall(function() body_edit:call("restore(app.BodyEditContext, app.PretenderContext)", ctx, pret) end)
		if model_editor then
			pcall(function() model_editor:call("collectParam", true) end)
			pcall(function() model_editor:call("copyContext") end)
		end
		pcall(function() body_edit:call("setupApplyEditScales") end)
	end
	return n
end

local function read_fusion_for(hash)
	local dict = try_call(model_editor, "getBodyEditValue")
	if dict == nil then return nil, "no_dict" end
	for _, kv in ipairs(dict_items(dict, 128)) do
		if kv.k == hash then
			local fv = kv.v
			if fv == nil then return nil, "nil_value" end
			local out = {}
			for _, name in ipairs(FUSION_FIELDS) do
				local v = get_field(fv, name)
				if type(v) == "number" then
					out[name] = v
				end
			end
			-- 属性式兜底（get_Xxx）
			for _, name in ipairs({ "DefaultRatio", "MinRatio", "MaxRatio", "DefaultValue", "MinValue", "MaxValue" }) do
				if out[name] == nil then
					local v = try_call(fv, "get_" .. name)
					if type(v) == "number" then out[name] = v end
				end
			end
			out.type = tname(fv)
			return out, nil
		end
	end
	return nil, "not_in_dict"
end

local function init()
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	model_editor = ctrl and ctrl:call("get_ModelEditor") or nil
	local preview = model_editor and model_editor:call("get_PreviewModelObj") or nil
	if preview == nil then
		write_state({ ok = false, stage = "no_preview" })
		return false
	end
	body_edit = preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
	if body_edit == nil and model_editor then body_edit = model_editor:call("get_BodyEdit") end
	ctx = body_edit and get_field(body_edit, "_BodyEditContext") or nil
	if ctx == nil and model_editor then
		local be = model_editor:call("get_BodyEdit")
		ctx = be and get_field(be, "_BodyEditContext") or nil
	end
	if ctx == nil then
		write_state({ ok = false, stage = "no_edit_context" })
		return false
	end
	local vals = get_field(ctx, "_EditValues")
	if vals == nil then
		write_state({ ok = false, stage = "no_edit_values" })
		return false
	end
	local n = 0
	pcall(function() n = vals:get_size() end)
	for i = 0, n - 1 do
		local ev = vals[i]
		if ev then
			local h, v = get_field(ev, "_EditKeyHash"), get_field(ev, "_Value")
			if type(h) == "number" and type(v) == "number" then original[h] = v end
		end
	end
	if next(original) == nil then
		write_state({ ok = false, stage = "no_entries" })
		return false
	end
	local gender = nil
	local pg = get_field(body_edit, "_PrevGender")
	if pg ~= nil then pcall(function() gender = get_field(pg, "_Value") end) end
	local consts = static_numbers("app.CharacterEditDefine")
	local keep = {}
	for k, v in pairs(consts) do
		if string.find(k, "EditVal") or string.find(k, "Height") or string.find(k, "Default") then keep[k] = v end
	end
	result = {
		at = os.date("%Y-%m-%d %H:%M:%S"),
		gender = gender,
		edit_values = #vals,
		consts = keep,
		consts_all = consts,
		cases = {},
	}
	write_state({ ok = true, stage = "init", entries = #vals, cases = #CASES })
	return true
end

local function next_step()
	-- 进入下一个 (case, value)；ci / vi 都按 Lua 习惯从 1 起
	while true do
		state.vi = state.vi + 1
		local case = CASES[state.ci]
		if case == nil then
			local restored = restore()
			done = true
			local ok = json.dump_file(OUT, result)
			write_state({ ok = ok, stage = "done", steps = steps_done, fusionMissing = fusion_missing, restored = restored })
			status_text = "DONE  " .. tostring(steps_done) .. " steps / missing " .. tostring(fusion_missing)
			status_color = 0xff66ff66
			print("[dd2_clamp_map] done steps=" .. tostring(steps_done) .. " missing=" .. tostring(fusion_missing))
			return
		end
		local value = case.values[state.vi]
		if value ~= nil then
			state.phase = "waiting"
			state.wait = SETTLE
			setting(case.hash, value)
			state.pending = { ci = state.ci, value = value }
			status_text = string.format("%d/%d %s = %s", state.ci, #CASES, case.name, tostring(value))
			return
		end
		state.vi = 0
		state.ci = state.ci + 1
	end
end

re.on_frame(function()
	if not done then
		local d9, d10 = false, false
		pcall(function() d9 = reframework:is_key_down(0x78) == true end)
		pcall(function() d10 = reframework:is_key_down(0x79) == true end)
		if d9 and not f9_down and not armed then armed = true end
		if d10 and not f10_down and armed and not done then
			done = true
			restore()
			write_state({ ok = false, stage = "aborted", steps = steps_done })
			status_text = "ABORTED"
			status_color = 0xffff6666
		end
		f9_down, f10_down = d9, d10
	end
	if status_text then pcall(function() draw.text(status_text, 60, 80, status_color) end) end
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	if state.phase == "idle" then
		if not init() then
			done = true
			status_text = "INIT FAILED"
			status_color = 0xffff6666
			return
		end
		state.phase = "next"
		next_step()
		return
	end
	if state.phase == "waiting" then
		if state.wait > 0 then state.wait = state.wait - 1; return end
		local p = state.pending
		local case = CASES[p.ci]
		if result.cases[p.ci] == nil then
			result.cases[p.ci] = { hash = case.hash, name = case.name, steps = {} }
		end
		local fusion, err = read_fusion_for(case.hash)
		if fusion == nil then fusion_missing = fusion_missing + 1 end
		table.insert(result.cases[p.ci].steps, { set = p.value, found = fusion ~= nil, err = err, fusion = fusion })
		steps_done = steps_done + 1
		state.pending = nil
		state.phase = "next"
		next_step()
	end
end)

re.on_draw_ui(function()
	if not imgui then return end
	imgui.text("MME clamp map (UI vs internal)")
	if not done and imgui.button(armed and "running..." or "start (or F9)") then armed = true end
	imgui.text(done and "done" or (armed and "running" or "F9 = start, F10 = abort"))
	if armed and not done and status_text then imgui.text(status_text) end
end)

pcall(function() write_state({ ok = true, stage = "loaded" }) end)
