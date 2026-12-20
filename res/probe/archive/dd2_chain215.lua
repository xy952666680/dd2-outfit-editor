-- MME 探针 #18：身高=215 状态下读骨链世界矩阵（定继承）
--
-- 事实（探针 #15/#17）：
--   捏人控件 app.GUICharaEditCtrl
--     ctrl.Edit.BodyEdit._BodyEditContext  ← 这个上下文里身高 = 215（正确的那份）
--     _EditVariables 里 1497737450 = 215 时才算数
--   via.Joint 有 get_WorldMatrix / get_Position / get_LocalScale / get_BaseLocalScale / get_Parent
--
-- 输出：reframework/data/dd2_chain215.json
-- 用法：捏人「详细编辑」→ 身高拖到最大 → 等 1 秒 → Reset Scripts → F9

local OUT = "dd2_chain215.json"
local STATE = "dd2_chain215_state.json"
local HEIGHT_HASH = 1497737450
local NEED_MIN = 200.0     -- 身高低于这个就当没拖到位，直接报错不导出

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

local function vec3(v)
	if v == nil then return nil end
	local x, y, z = get_field(v, "x"), get_field(v, "y"), get_field(v, "z")
	if type(x) == "number" then return { x, y, z } end
	return nil
end

local function mat_scale(m)
	if m == nil then return nil end
	local sets = {
		{ { "m00","m01","m02" }, { "m10","m11","m12" }, { "m20","m21","m22" } },
		{ { "m0","m4","m8" }, { "m1","m5","m9" }, { "m2","m6","m10" } },
	}
	for _, s in ipairs(sets) do
		local ok = true; local r = {}
		for i = 1, 3 do
			local a, b, c = get_field(m, s[i][1]), get_field(m, s[i][2]), get_field(m, s[i][3])
			if type(a) ~= "number" or type(b) ~= "number" or type(c) ~= "number" then ok = false; break end
			r[i] = math.sqrt(a*a + b*b + c*c)
		end
		if ok then return r end
	end
	return nil
end

local function mat_pos(m)
	if m == nil then return nil end
	for _, ks in ipairs({ { "m30","m31","m32" }, { "m12","m13","m14" }, { "m3","m7","m11" } }) do
		local x, y, z = get_field(m, ks[1]), get_field(m, ks[2]), get_field(m, ks[3])
		if type(x) == "number" and type(y) == "number" and type(z) == "number" then return { x, y, z } end
	end
	return nil
end

local function height_of(be)
	local ctx = be and get_field(be, "_BodyEditContext")
	local vals = ctx and get_field(ctx, "_EditValues")
	if not (vals and vals.get_size) then return nil end
	for i = 0, vals:get_size() - 1 do
		local ev; pcall(function() ev = vals[i] end)
		if ev and get_field(ev, "_EditKeyHash") == HEIGHT_HASH then
			return get_field(ev, "_Value")
		end
	end
	return nil
end

local function joint_rec(j)
	if j == nil then return nil end
	local wm = try_call(j, "get_WorldMatrix")
	local lm = try_call(j, "get_LocalMatrix")
	return {
		name = try_call(j, "get_Name"),
		hash = try_call(j, "get_NameHash"),
		world_scale = mat_scale(wm),
		world_pos = mat_pos(wm) or vec3(try_call(j, "get_Position")),
		local_scale = mat_scale(lm) or vec3(try_call(j, "get_LocalScale")),
		local_pos = mat_pos(lm) or vec3(try_call(j, "get_LocalPosition")),
		base_local_scale = vec3(try_call(j, "get_BaseLocalScale")),
	}
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), tries = {}, chain = {} }

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl == nil then return "no_ctrl" end

	-- 候选 BodyEditor：ctrl.Edit.BodyEdit 是第一顺位（探针 #17 里这份身高=215）
	local cands = {}
	local edit = get_field(ctrl, "Edit")
	if edit then
		local be = get_field(edit, "BodyEdit")
		if be ~= nil then cands[#cands + 1] = { be, "ctrl.Edit.BodyEdit" } end
		local ec = get_field(edit, "EditCtrl")
		if ec then
			local be2 = get_field(ec, "BodyEdit")
			if be2 ~= nil then cands[#cands + 1] = { be2, "ctrl.Edit.EditCtrl.BodyEdit" } end
		end
	end
	local me = get_field(ctrl, "<ModelEditor>k__BackingField") or get_field(ctrl, "ModelEditor")
	if me then
		local be3 = get_field(me, "<BodyEdit>k__BackingField") or get_field(me, "BodyEdit")
		if be3 ~= nil then cands[#cands + 1] = { be3, "ctrl.ModelEditor.BodyEdit" } end
	end

	local pick, pick_label, pick_height
	for _, c in ipairs(cands) do
		local h = height_of(c[1])
		res.tries[#res.tries + 1] = { label = c[2], type = tname(c[1]), height = h }
		if h ~= nil and h >= NEED_MIN and pick == nil then
			pick, pick_label, pick_height = c[1], c[2], h
		end
	end
	res.picked = pick_label
	res.height = pick_height
	if pick == nil then
		return "height_not_max"
	end

	local cb = get_field(pick, "_CharacterBuilder")
	res.builder_type = tname(cb)
	if cb == nil then return "no_builder" end
	res.is_edit_model = get_field(cb, "<IsEditModel>k__BackingField")
	res.build_no = get_field(cb, "<BuildNo>k__BackingField")

	-- 关节入口：EyeProtrusionControl._HeadJoint（探针 #10 验证过是 Head_0）
	local epc = get_field(cb, "<EyeProtrusionControl>k__BackingField") or get_field(cb, "EyeProtrusionControl")
	local head = epc and get_field(epc, "_HeadJoint")
	res.entry = "EyeProtrusionControl._HeadJoint"
	if head == nil then
		local ecc = get_field(cb, "<EditCheekCorrection>k__BackingField") or get_field(cb, "EditCheekCorrection")
		head = ecc and get_field(ecc, "_HeadJoint")
		res.entry = "EditCheekCorrection._HeadJoint"
	end
	if head == nil then return "no_head_joint" end

	local j = head
	for i = 1, 16 do
		if j == nil then break end
		local r = joint_rec(j)
		if r == nil then break end
		r.level = i
		res.chain[#res.chain + 1] = r
		j = try_call(j, "get_Parent")
	end

	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = "done", height = pick_height, chain = #res.chain, picked = pick_label })
	status_text = "DONE 身高=" .. tostring(pick_height) .. " 骨链 " .. tostring(#res.chain)
	status_color = 0xff66ff66
	print("[dd2_chain215] ok height=" .. tostring(pick_height) .. " chain=" .. tostring(#res.chain))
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
	imgui.text("MME chain 215")
	imgui.text(done and "done" or (armed and "running..." or "F9 = dump (needs height >= 200)"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_chain215] " .. err)
	end
end)
