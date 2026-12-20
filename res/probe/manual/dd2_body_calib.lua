-- DD2 体型滑块标定工具（手动触发）
--   F9  开始；F10 中止并恢复原值
--   只改内存里的 BodyEditContext._EditValues，不写存档 / 不改 pak
--   输出 dd2_body_calib.json + dd2_body_calib_state.json
--   前置：reframework/data/body-sliders.json（工具数据目录里的同一份）
--   用法：详细编辑界面 → Reset Scripts → F9；跑完屏幕弹“测试结束”

local OUT = "dd2_body_calib.json"
local STATE = "dd2_body_calib_state.json"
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

local function set_field(obj, name, value)
	local ok = pcall(function() obj:set_field(name, value) end)
	if ok then return true end
	local ok2 = pcall(function() obj[name] = value end)
	return ok2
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

local function jsnap(root, names)
	local out = {}
	for _, name in ipairs(names) do
		local ok, joint = pcall(function() return root:getJointByName(name) end)
		if ok and joint then
			local b = { name = name }
			local okp, p = pcall(function() return joint:call("get_LocalPosition") end)
			if okp and p then b.p = comps(p) end
			local okr, r = pcall(function() return joint:call("get_LocalRotation") end)
			if okr and r then b.r = comps(r) end
			local oks, s = pcall(function() return joint:call("get_LocalScale") end)
			if oks and s then b.s = comps(s) end
			out[#out + 1] = b
		end
	end
	return out
end

local function write_state(t)
	t.at = os.date("%Y-%m-%d %H:%M:%S")
	pcall(function() json.dump_file(STATE, t) end)
end

local function find_editor()
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	local me = ctrl and ctrl:call("get_ModelEditor") or nil
	local preview = me and me:call("get_PreviewModelObj") or nil
	local be = preview and preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor")) or nil
	local r = be and be:get_GameObject() and be:get_GameObject():get_Transform() or nil
	return be, r, me
end

local function load_joint_names()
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
	return names
end

local started = false
local armed = false
local edit_list = {}        -- { {hash=, label=}, ... }
local ev_by_hash = {}
local original = {}
local result = {}
local names = {}
local idx = 1
local phase = 1
local wait = 0
local body_editor, root, model_editor
local body_edit = nil
local ctx = nil
local init_debug = nil
local done = false

local function set_neutral()
	for _, e in ipairs(edit_list) do
		local ev = ev_by_hash[e.hash]
		if ev then
			pcall(function() ev:call("set_Value", e.neutral) end)
			if body_edit then pcall(function() body_edit:call("setEditValue(app.BodyEditID, System.Single, System.Boolean)", e.hash, e.neutral + 0.0, true) end) end
			if ctx then pcall(function() ctx:call("setEditValue(app.BodyEditID, System.Single, System.Boolean)", e.hash, e.neutral + 0.0, true) end) end
			set_field(ev, "_Value", e.neutral)
		end
	end
end

local function set_one(e, value)
	set_neutral()
	local ev = ev_by_hash[e.hash]
	if ev then
		pcall(function() ev:call("set_Value", value) end)
		if body_edit then pcall(function() body_edit:call("setEditValue(app.BodyEditID, System.Single, System.Boolean)", e.hash, value + 0.0, true) end) end
		if ctx then pcall(function() ctx:call("setEditValue(app.BodyEditID, System.Single, System.Boolean)", e.hash, value + 0.0, true) end) end
		set_field(ev, "_Value", value)
	end
end

local function apply()
	-- 1) CharacterManager 的导入路径：restore(context, pretender) 会把编辑值重建到预览。
	local pret = get_field(body_editor, "_PretenderContext")
	pcall(function() body_editor:call("restore(app.BodyEditContext, app.PretenderContext)", ctx, pret) end)
	-- 2) Transmogify 的路径：collectParam/copyContext。
	pcall(function() model_editor:call("resetAllPresetNo") end)
	pcall(function() model_editor:call("collectParam", true) end)
	pcall(function() model_editor:call("copyContext") end)
	local ok, err = pcall(function() body_editor:call("setupApplyEditScales") end)
	return ok, err
end

local function restore()
	if body_editor and ev_by_hash then
		for hash, v in pairs(original) do
			local ev = ev_by_hash[hash]
			if ev then set_field(ev, "_Value", v) end
		end
		pcall(function() model_editor:call("resetAllPresetNo") end)
		pcall(function() model_editor:call("collectParam", true) end)
		pcall(function() model_editor:call("copyContext") end)
		pcall(function() body_editor:call("setupApplyEditScales") end)
	end
end

local function init()
	body_editor, root, model_editor = find_editor()
	if not body_editor or not root then return false end
	if model_editor then pcall(function() body_edit = model_editor:call("get_BodyEdit") end) end
	names = load_joint_names()
	local ctx0 = get_field(body_editor, "_BodyEditContext")
	ctx = ctx0
	local vals = ctx and get_field(ctx, "_EditValues") or nil
	if not vals and model_editor then
		pcall(function() ctx0 = model_editor:call("get_BodyEdit") end)
		ctx = ctx0
		vals = ctx and get_field(ctx, "_EditValues") or nil
	end
	if not vals then
		init_debug = { has_editor = body_editor ~= nil, has_ctx = ctx ~= nil,
			ctx_type = ctx and tname and tname(ctx) or nil, has_vals = vals ~= nil }
		return false
	end

	local ids = get_field(ctx, "BodyEditIDs")
	local label_by_hash = {}
	if ids and ids.get_size then
		local n = ids:get_size()
		for i = 0, n - 1 do
			local id = ids[i]
			if id then
				local okf, fields = pcall(function() return id:get_type_definition():get_fields() end)
				if okf and fields then
					for _, f in ipairs(fields) do
						local fn, fv = nil, nil
						pcall(function() fn = f:get_name() end)
						pcall(function() fv = f:get_data(id) end)
						if fn and type(fv) == "number" and fn ~= "value__" then label_by_hash[fv] = fn end
					end
				end
			end
		end
	end

	local n = 0
	pcall(function() n = vals:get_size() end)
	for i = 0, n - 1 do
		local ev = vals[i]
		if ev then
			local h = get_field(ev, "_EditKeyHash")
			local v = get_field(ev, "_Value")
			if type(h) == "number" and type(v) == "number" then
				ev_by_hash[h] = ev
				original[h] = v
				local label = label_by_hash[h] or tostring(h)
				local neutral, plus, minus = 0, 100, -100
				if label == "General_Height_Height" or h == 1497737450 then neutral, plus, minus = 180, 215, 140 end
				edit_list[#edit_list + 1] = { hash = h, label = label, neutral = neutral, plus = plus, minus = minus }
			end
		end
	end
	if #edit_list == 0 or #names == 0 then return false end

	table.sort(edit_list, function(a, b)
		if a.hash == 1497737450 then return true end
		if b.hash == 1497737450 then return false end
		return a.label < b.label
	end)
	local gender_value = nil
	local pg = get_field(body_editor, "_PrevGender")
	if pg then pcall(function() gender_value = get_field(pg, "_Value") end) end
	result = { version = 1, at = os.date("%Y-%m-%d %H:%M:%S"), gender = gender_value, original = original, edits = {} }
	write_state({ ok = true, stage = "init", edits = #edit_list, joints = #names })
	return true
end

local function abort()
	if body_editor then restore() end
	done = true
	write_state({ ok = false, stage = "aborted" })
	print("[dd2_body_calib] aborted")
end

local f9_down, f10_down = false, false
local status_text = nil
local status_color = 0xff66ff66

re.on_frame(function()
	local d9 = reframework:is_key_down(0x78) == true   -- F9
	local d10 = reframework:is_key_down(0x79) == true  -- F10
	if d9 and not f9_down and not started and not done then
		armed = true
		print("[dd2_body_calib] armed by F9")
	end
	if d10 and not f10_down and not done then
		status_text = "测试中止 CALIBRATION ABORTED"
		status_color = 0xff6666ff
		abort()
	end
	if status_text then
		pcall(function() draw.text(status_text, 60, 80, status_color) end)
	end
	f9_down, f10_down = d9, d10
end)

re.on_draw_ui(function()
	if not imgui then return end
	imgui.text("MME body calibration")
	imgui.text("F9 = start, F10 = abort")
	imgui.text(started and ("running: " .. tostring(edit_list[idx] and edit_list[idx].label or "done"))
		or (done and "finished/aborted" or "waiting for F9"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done then return end
	if not started then
		if not armed then return end
		started = true
		if not init() then
			write_state({ ok = false, stage = "init_failed", debug = init_debug })
			status_text = "测试失败 INIT FAILED"
			status_color = 0xff6666ff
			done = true
		end
		return
	end
	if wait > 0 then wait = wait - 1; return end

	if idx > #edit_list then
		restore()
		done = true
		result.done = true
		json.dump_file(OUT, result)
		write_state({ ok = true, stage = "done", edits = #edit_list })
		status_text = "测试结束 CALIBRATION DONE"
		status_color = 0xff66ff66
		print("[dd2_body_calib] done")
		return
	end

	local e = edit_list[idx]
	if phase == 1 then
		set_neutral()
		local ok, err = apply()
		if not ok then
			restore(); done = true
			write_state({ ok = false, stage = "apply_failed", edit = e.label, error = tostring(err) })
			return
		end
		wait = 3
		phase = 2
		return
	elseif phase == 2 then
		result.neutral = jsnap(root, names)
		set_one(e, e.plus)
		local readback = get_field(ev_by_hash[e.hash], "_Value")
		if type(readback) ~= "number" or math.abs(readback - e.plus) > 0.01 then
			restore()
			done = true
			status_text = "写入失败 WRITE FAILED"
			status_color = 0xff6666ff
			write_state({ ok = false, stage = "write_failed", edit = e.label, want = e.plus, readback = readback })
			return
		end
		local ok, err = apply()
		if not ok then
			restore(); done = true
			write_state({ ok = false, stage = "apply_failed", edit = e.label, error = tostring(err) })
			return
		end
		write_state({ ok = true, stage = "probe", edit = e.label, want = e.plus, readback = readback, index = idx, total = #edit_list })
		wait = 3
		phase = 3
		return
	elseif phase == 3 then
		local rec = { hash = e.hash, label = e.label, plus_value = e.plus, plus = jsnap(root, names) }
		if e.hash == 1497737450 then
			local nHip, pHip = nil, nil
			for _, b in ipairs(result.neutral) do if b.name == "Hip" then nHip = b end end
			for _, b in ipairs(rec.plus) do if b.name == "Hip" then pHip = b end end
			if not nHip or not pHip or math.abs(pHip.s.x - nHip.s.x) < 1e-5 then
				restore(); done = true
				status_text = "无效果 NO EFFECT"
				status_color = 0xff6666ff
				write_state({ ok = false, stage = "no_effect", edit = e.label,
					neutral = nHip and nHip.s or nil, plus = pHip and pHip.s or nil })
				return
			end
		end
		result.edits[#result.edits + 1] = rec
		set_one(e, e.minus)
		local ok, err = apply()
		if not ok then
			restore(); done = true
			write_state({ ok = false, stage = "apply_failed", edit = e.label, error = tostring(err) })
			return
		end
		wait = 3
		phase = 4
		return
	elseif phase == 4 then
		local rec = result.edits[#result.edits]
		rec.minus_value = e.minus
		rec.minus = jsnap(root, names)
		json.dump_file(OUT, result)
		write_state({ ok = true, stage = "progress", edit = e.label, index = idx, total = #edit_list })
		print("[dd2_body_calib] " .. tostring(idx) .. "/" .. tostring(#edit_list) .. " " .. e.label)
		idx = idx + 1
		phase = 1
		wait = 2
	end
end)
