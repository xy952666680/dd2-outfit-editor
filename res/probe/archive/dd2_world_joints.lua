-- MME 探针 #11：读「世界矩阵」——判断游戏里关节缩放到底继不继承
--
-- 为什么需要：局部数据（#9/#8 拿到的）只能看出「每根骨自己的缩放 ≈1.19、位置几乎不动」，
-- 看不出子关节的世界缩放是不是被父级放大过。继承 / 不继承，画面高度差一倍。
--
-- 输出：reframework/data/dd2_world_joints.json
--   每个关节：局部 s/p、世界 s/p（有就都记）
-- 用法：进捏人「详细编辑」→ 把「身高」拖到最大 → Reset Scripts → F9

local OUT = "dd2_world_joints.json"
local STATE = "dd2_world_joints_state.json"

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

local function num(v)
	if type(v) == "number" then return v end
	return nil
end

-- 从 via.Matrix4x4 里取缩放（三个基向量的长度）
local function matrix_scale(m)
	if m == nil then return nil end
	local out = {}
	for i, key in ipairs({ "m00", "m01", "m02", "m10", "m11", "m12", "m20", "m21", "m22" }) do
		local v = get_field(m, key)
		if type(v) ~= "number" then return nil end
		out[i] = v
	end
	local sx = math.sqrt(out[1]^2 + out[2]^2 + out[3]^2)
	local sy = math.sqrt(out[4]^2 + out[5]^2 + out[6]^2)
	local sz = math.sqrt(out[7]^2 + out[8]^2 + out[9]^2)
	return { sx, sy, sz }
end

local function matrix_pos(m)
	if m == nil then return nil end
	local x, y, z = get_field(m, "m30"), get_field(m, "m31"), get_field(m, "m32")
	if type(x) == "number" and type(y) == "number" and type(z) == "number" then return { x, y, z } end
	-- 有的版本在 w 轴
	x, y, z = get_field(m, "m03"), get_field(m, "m13"), get_field(m, "m23")
	if type(x) == "number" then return { x, y, z } end
	return nil
end

local function joint_record(j)
	local rec = { name = try_call(j, "get_Name"), hash = try_call(j, "get_NameHash") }
	local tr = try_call(j, "get_Transform")
	rec.transform_type = tr and tname(tr) or nil
	-- 局部
	local lm = try_call(j, "get_LocalMatrix") or get_field(j, "LocalMatrix")
	if lm then rec.loc = { s = matrix_scale(lm), p = matrix_pos(lm) } end   -- local 是保留字，字段名用 loc
	-- 世界
	local wm = try_call(j, "get_WorldMatrix") or get_field(j, "WorldMatrix")
	if wm then rec.world = { s = matrix_scale(wm), p = matrix_pos(wm) } end
	-- 有的是 Transform 上的
	if tr then
		local ms = try_call(tr, "get_Matrix") or try_call(tr, "get_WorldMatrix")
		if ms then rec.transform_matrix = { s = matrix_scale(ms), p = matrix_pos(ms) } end
		local wp = try_call(tr, "get_Position")
		local ws = try_call(tr, "get_Scale")
		if wp then rec.transform_pos = { get_field(wp, "x"), get_field(wp, "y"), get_field(wp, "z") } end
		if ws then rec.transform_scale = { get_field(ws, "x"), get_field(ws, "y"), get_field(ws, "z") } end
	end
	return rec
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), joints = {} }

	-- 找当前预览模型的骨架根
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	local model_editor = ctrl and ctrl:call("get_ModelEditor") or nil
	local preview = model_editor and model_editor:call("get_PreviewModelObj") or nil
	if preview == nil then return "no_preview" end
	res.preview_type = tname(preview)

	local tr = preview:call("getComponent(System.Type)", sdk.typeof("via.Transform"))
	if tr == nil then return "no_transform" end
	res.transform_type = tname(tr)

	-- 遍历所有子 Transform，每个都记位置/缩放（via.Transform 上的 get_Position/Scale 是世界值）
	local seen = 0
	local function walk(t, depth)
		if t == nil or seen > 800 then return end
		local go = try_call(t, "get_GameObject")
		local name = go and try_call(go, "get_Name") or "?"
		local pos = try_call(t, "get_Position")
		local scl = try_call(t, "get_Scale")
		seen = seen + 1
		res.joints[#res.joints + 1] = {
			name = name, depth = depth,
			p = pos and { get_field(pos, "x"), get_field(pos, "y"), get_field(pos, "z") } or nil,
			s = scl and { get_field(scl, "x"), get_field(scl, "y"), get_field(scl, "z") } or nil,
		}
		local child = try_call(t, "get_Child")
		local guard = 0
		while child ~= nil and guard < 200 do
			walk(child, depth + 1)
			child = try_call(child, "get_Next")
			guard = guard + 1
		end
	end
	walk(tr, 0)

	-- 顺带把当前编辑值记下来（确认身高是不是在最大）
	local be = preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
	local ctx = be and get_field(be, "_BodyEditContext") or nil
	local vals = ctx and get_field(ctx, "_EditValues") or nil
	if vals and vals.get_size then
		res.edit_values = {}
		for i = 0, vals:get_size() - 1 do
			local ev = vals[i]
			if ev then
				local h, v = get_field(ev, "_EditKeyHash"), get_field(ev, "_Value")
				if type(h) == "number" and v ~= nil and math.abs(v) > 0.001 then
					res.edit_values[#res.edit_values + 1] = { hash = h, value = v }
				end
			end
		end
	end

	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = "done", joints = #res.joints,
		height = (function()
			for _, kv in ipairs(res.edit_values or {}) do
				if kv.hash == 1497737450 then return kv.value end
			end
		end)() })
	status_text = "DONE world joints " .. tostring(#res.joints)
	status_color = 0xff66ff66
	print("[dd2_world_joints] ok joints=" .. tostring(#res.joints))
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
	imgui.text("MME world joints")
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
		print("[dd2_world_joints] " .. err)
	end
end)
