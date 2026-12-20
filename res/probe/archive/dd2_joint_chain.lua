-- MME 探针 #13：读整条骨链的世界矩阵（判继承）
--
-- 依据（探针 #12 拿到的接口，不是猜）：
--   via.Joint: get_Name / get_NameHash / get_Position / get_LocalPosition /
--              get_LocalScale / get_WorldMatrix / get_LocalMatrix /
--              get_BaseLocalScale / get_Parent / get_Owner
--   via.render.Mesh 没有 get_Skeleton，所以走组件上的关节引用：
--   app.EyeProtrusionControl._HeadJoint 在探针 #10 里读出过 Head_0 / 3430261757
--
-- 用法：捏人「详细编辑」→ 把身高拖到最大 → Reset Scripts → F9
-- 输出：reframework/data/dd2_joint_chain.json

local OUT = "dd2_joint_chain.json"
local STATE = "dd2_joint_chain_state.json"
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

local function vec3str(v)
	if v == nil then return nil end
	local x, y, z = get_field(v, "x"), get_field(v, "y"), get_field(v, "z")
	if type(x) == "number" then return { x, y, z } end
	return nil
end

-- via.mat4 的实际字段名按行取，两种命名都试
local function mat_scale(m)
	if m == nil then return nil end
	local keys = {
		{ "m00","m01","m02" }, { "m10","m11","m12" }, { "m20","m21","m22" },
	}
	local alt = {
		{ "m0","m4","m8" }, { "m1","m5","m9" }, { "m2","m6","m10" },
	}
	local out = {}
	for pass = 1, 2 do
		local set = (pass == 1) and keys or alt
		out = {}
		local ok = true
		for r = 1, 3 do
			local a, b, c = get_field(m, set[r][1]), get_field(m, set[r][2]), get_field(m, set[r][3])
			if type(a) ~= "number" or type(b) ~= "number" or type(c) ~= "number" then ok = false; break end
			out[r] = { a, b, c }
		end
		if ok then
			return {
				math.sqrt(out[1][1]^2 + out[1][2]^2 + out[1][3]^2),
				math.sqrt(out[2][1]^2 + out[2][2]^2 + out[2][3]^2),
				math.sqrt(out[3][1]^2 + out[3][2]^2 + out[3][3]^2),
			}
		end
	end
	return nil
end

local function mat_pos(m)
	if m == nil then return nil end
	for _, ks in ipairs({ { "m30","m31","m32" }, { "m12","m13","m14" }, { "m3","m7","m11" } }) do
		local x, y, z = get_field(m, ks[1]), get_field(m, ks[2]), get_field(m, ks[3])
		if type(x) == "number" and type(y) == "number" and type(z) == "number" then
			return { x, y, z }
		end
	end
	return nil
end

local function joint_rec(j)
	if j == nil then return nil end
	local rec = { name = try_call(j, "get_Name"), hash = try_call(j, "get_NameHash") }
	rec.world_scale = mat_scale(try_call(j, "get_WorldMatrix"))
	rec.world_pos = mat_pos(try_call(j, "get_WorldMatrix")) or vec3str(try_call(j, "get_Position"))
	rec.local_scale = mat_scale(try_call(j, "get_LocalMatrix")) or vec3str(try_call(j, "get_LocalScale"))
	rec.local_pos = mat_pos(try_call(j, "get_LocalMatrix")) or vec3str(try_call(j, "get_LocalPosition"))
	rec.base_local_scale = vec3str(try_call(j, "get_BaseLocalScale"))
	rec.owner = tname(try_call(j, "get_Owner"))
	return rec
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), chain = {}, others = {} }

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	local model_editor = ctrl and ctrl:call("get_ModelEditor") or nil
	local preview = model_editor and model_editor:call("get_PreviewModelObj") or nil
	if preview == nil then return "no_preview" end
	local be = preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
	local cb = be and get_field(be, "_CharacterBuilder")
	if cb == nil then return "no_builder" end

	-- 当前身高值（确认是不是拖到最大了）
	local ctx = get_field(be, "_BodyEditContext")
	local vals = ctx and get_field(ctx, "_EditValues")
	res.edit_values = {}
	if vals and vals.get_size then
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

	-- 从组件上取已知关节
	local epc = get_field(cb, "<EyeProtrusionControl>k__BackingField") or get_field(cb, "EyeProtrusionControl")
	local ecc = get_field(cb, "<EditCheekCorrection>k__BackingField") or get_field(cb, "EditCheekCorrection")

	local head = epc and get_field(epc, "_HeadJoint") or nil
	if head == nil and ecc then head = get_field(ecc, "_HeadJoint") end
	if head == nil then return "no_head_joint" end

	-- 顺着父关节往上走，记录整条链
	local j = head
	for i = 1, 14 do
		local rec = joint_rec(j)
		if rec == nil then break end
		rec.level = i
		res.chain[#res.chain + 1] = rec
		local p = try_call(j, "get_Parent")
		if p == nil then break end
		j = p
	end

	-- 另外几个单点参考（有就记）
	local extras = {
		{ "FacialJnt_Face", epc and get_field(epc, "_FacialJntFaceJoint") },
		{ "L_Eye", epc and get_field(epc, "_LEyeJoint") },
		{ "CheekL", ecc and get_field(ecc, "_LCheekFat_BlendJoint") },
	}
	for _, e in ipairs(extras) do
		if e[2] ~= nil then
			local r = joint_rec(e[2])
			if r then r.tag = e[1]; res.others[#res.others + 1] = r end
		end
	end

	local height
	for _, kv in ipairs(res.edit_values) do
		if kv.hash == HEIGHT_HASH then height = kv.value end
	end
	res.height_value = height

	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = "done", chain = #res.chain, height = height })
	status_text = "DONE chain " .. tostring(#res.chain) .. " / 身高 " .. tostring(height)
	status_color = 0xff66ff66
	print("[dd2_joint_chain] ok chain=" .. tostring(#res.chain) .. " height=" .. tostring(height))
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
	imgui.text("MME joint chain probe")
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
		print("[dd2_joint_chain] " .. err)
	end
end)
