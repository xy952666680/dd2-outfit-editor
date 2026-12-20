-- MME 探针 #14：先确认「读的是不是捏人预览」，再读骨链
--
-- 上一版问题：捏人里身高 215、游戏里 160，探针却读到 160 —— 说明拿到的对象是玩家角色，
-- 不是捏人预览。这一版加身份校验：把候选对象的名字、IsEditModel、身高值全部记下来，
-- 只有 IsEditModel == true 的那份才当作数据导出。
--
-- 用法：进捏人「详细编辑」→ 身高拖到最大 → Reset Scripts → F9
-- 输出：reframework/data/dd2_creator_probe.json

local OUT = "dd2_creator_probe.json"
local STATE = "dd2_creator_probe_state.json"
local HEIGHT_HASH = 1497737450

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
		local ok = true
		local r = {}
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

-- 读某个 BodyEditor 的当前编辑值里，身高是多少
local function height_of(be)
	local ctx = be and get_field(be, "_BodyEditContext")
	local vals = ctx and get_field(ctx, "_EditValues")
	if not (vals and vals.get_size) then return nil end
	for i = 0, vals:get_size() - 1 do
		local ev = vals[i]
		if ev then
			local h, v = get_field(ev, "_EditKeyHash"), get_field(ev, "_Value")
			if h == HEIGHT_HASH then return v end
		end
	end
	return nil
end

local function describe(obj, label)
	if obj == nil then return { label = label, missing = true } end
	local rec = { label = label, type = tname(obj) }
	local go = try_call(obj, "get_GameObject") or obj
	rec.go_name = try_call(go, "get_Name")
	local be = try_call(obj, "getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
	if be == nil and tname(obj) == "app.BodyEditor" then be = obj end
	rec.has_body_editor = be ~= nil
	if be ~= nil then
		local cb = get_field(be, "_CharacterBuilder")
		rec.builder_type = tname(cb)
		if cb ~= nil then
			rec.is_edit_model = get_field(cb, "IsEditModel")
			rec.is_edit_model2 = get_field(cb, "<IsEditModel>k__BackingField")
			rec.build_no = get_field(cb, "<BuildNo>k__BackingField")
		end
		rec.height = height_of(be)
		rec.be = be
		rec.cb = cb
	end
	return rec
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), candidates = {} }

	local gui = sdk.get_managed_singleton("app.GuiManager")
	res.has_gui = gui ~= nil
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	res.has_ctrl = ctrl ~= nil
	if ctrl ~= nil then
		res.ctrl_type = tname(ctrl)
		local me = try_call(ctrl, "get_ModelEditor")
		res.has_model_editor = me ~= nil
		if me ~= nil then
			local prev = try_call(me, "get_PreviewModelObj")
			res.candidates[#res.candidates + 1] = describe(prev, "ModelEditor.get_PreviewModelObj")
			local be2 = try_call(me, "get_BodyEdit")
			res.candidates[#res.candidates + 1] = describe(be2, "ModelEditor.get_BodyEdit")
		end
	end

	-- 玩家角色（用来对比：如果这个也是 160，说明上面那个其实是玩家）
	local cm = sdk.get_managed_singleton("app.CharacterManager")
	local player = cm and (try_call(cm, "get_Player") or try_call(cm, "get_ManualPlayer"))
	if player ~= nil then
		res.candidates[#res.candidates + 1] = describe(player, "CharacterManager.get_Player")
	end

	-- 选 IsEditModel 为真的那个候选
	local pick, pick_label = nil, nil
	for _, c in ipairs(res.candidates) do
		if c.be ~= nil then
			local isEdit = (c.is_edit_model == true) or (c.is_edit_model2 == true)
			if isEdit and pick == nil then pick = c; pick_label = c.label end
		end
	end
	res.picked = pick_label

	if pick ~= nil and pick.cb ~= nil then
		local epc = get_field(pick.cb, "<EyeProtrusionControl>k__BackingField") or get_field(pick.cb, "EyeProtrusionControl")
		local head = epc and get_field(epc, "_HeadJoint")
		res.chain = {}
		local j = head
		for i = 1, 14 do
			if j == nil then break end
			local r = joint_rec(j)
			if r == nil then break end
			r.level = i
			res.chain[#res.chain + 1] = r
			j = try_call(j, "get_Parent")
		end
	end

	-- 清掉 userdata 再写文件
	for _, c in ipairs(res.candidates) do c.be = nil; c.cb = nil end

	local ok = json.dump_file(OUT, res)
	local height = pick and pick.height or nil
	write_state({ ok = ok, stage = "done", picked = pick_label, height = height,
		chain = res.chain and #res.chain or 0 })
	status_text = "DONE pick=" .. tostring(pick_label) .. " 身高=" .. tostring(height)
	status_color = 0xff66ff66
	print("[dd2_creator_probe] picked=" .. tostring(pick_label) .. " height=" .. tostring(height))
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
	imgui.text("MME creator probe")
	imgui.text(done and "done" or (armed and "running..." or "F9 = dump"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_creator_probe] " .. err)
	end
end)
