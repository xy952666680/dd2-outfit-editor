-- MME 探针 #12：摸清 via.Joint / via.render.Skeleton / via.render.Mesh 的接口，并读世界矩阵
--
-- 为什么：探针 #11 遍历 via.Transform 只拿到 6 个对象节点（PreviewModel/Underwear/head），
-- 骨骼不是 Transform 子节点，必须走 mesh 的 skeleton。
--
-- 输出：reframework/data/dd2_joint_api.json
--   api      —— 三个类型的字段/方法名（只看含 matrix/joint/skel/bound/vertex 的，避免爆量）
--   tries    —— 每个候选方法是否可用、返回什么类型
--   joints   —— 能拿到就用：每个关节的 name + hash + 世界缩放/位置（有就给）
--   edit_values —— 当前非零编辑值（确认身高被设成最大）
--
-- 用法：捏人「详细编辑」→ Reset Scripts → F9（脚本自己把身高设到 215）

local OUT = "dd2_joint_api.json"
local STATE = "dd2_joint_api_state.json"
local HEIGHT_HASH = 1497737450
local HEIGHT_MAX = 215.0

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

local function api_of(type_name, keep)
	local ok, td = pcall(function() return sdk.find_type_definition(type_name) end)
	if not ok or td == nil then return nil end
	local out = { name = type_name, fields = {}, methods = {} }
	local okf, fs = pcall(function() return td:get_fields() end)
	if okf and fs then
		for _, f in ipairs(fs) do
			local n = try_call(f, "get_name") or (function() local x; pcall(function() x = f:get_name() end); return x end)()
			if n and (keep == nil or n:lower():find(keep)) then
				local t; pcall(function() t = f:get_type():get_full_name() end)
				out.fields[#out.fields + 1] = { n = n, t = t }
			end
		end
	end
	local okm, ms = pcall(function() return td:get_methods() end)
	if okm and ms then
		for _, m in ipairs(ms) do
			local n; pcall(function() n = m:get_name() end)
			if n and (keep == nil or n:lower():find(keep)) then
				local r; pcall(function() r = m:get_return_type():get_full_name() end)
				out.methods[#out.methods + 1] = { n = n, ret = r }
			end
		end
	end
	return out
end

local function mat_scale(m)
	if m == nil then return nil end
	local v = {}
	for i, k in ipairs({ "m00","m01","m02","m10","m11","m12","m20","m21","m22" }) do
		v[i] = get_field(m, k)
		if type(v[i]) ~= "number" then return nil end
	end
	return { math.sqrt(v[1]^2+v[2]^2+v[3]^2), math.sqrt(v[4]^2+v[5]^2+v[6]^2), math.sqrt(v[7]^2+v[8]^2+v[9]^2) }
end

local function mat_pos(m)
	if m == nil then return nil end
	local x, y, z = get_field(m,"m30"), get_field(m,"m31"), get_field(m,"m32")
	if type(x) == "number" then return { x, y, z } end
	return nil
end

-- 把身高设到最大
local function set_height(body_editor, ctx)
	local ok = false
	if body_editor then
		ok = pcall(function()
			body_editor:call("setEditValue(app.BodyEditID, System.Single, System.Boolean)", HEIGHT_HASH, HEIGHT_MAX, true)
		end)
	end
	if not ok and ctx then
		ok = pcall(function()
			ctx:call("setEditValue(app.BodyEditID, System.Single, System.Boolean)", HEIGHT_HASH, HEIGHT_MAX, true)
		end)
	end
	return ok
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false
local phase = 0        -- 0=还没设值 1=已设值等待帧数
local wait_frames = 0

local function find_editor()
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	local model_editor = ctrl and ctrl:call("get_ModelEditor") or nil
	local preview = model_editor and model_editor:call("get_PreviewModelObj") or nil
	if preview == nil then return nil, nil, nil end
	local be = preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
	local ctx = be and get_field(be, "_BodyEditContext") or nil
	return preview, be, ctx
end

local function grab(preview, be, ctx)
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), api = {}, tries = {}, joints = {} }

	res.api["via.Joint"] = api_of("via.Joint", nil)
	res.api["via.render.Skeleton"] = api_of("via.render.Skeleton", "joint")
	res.api["via.render.Mesh"] = api_of("via.render.Mesh", "skel")
	local m2 = api_of("via.render.Mesh", "matrix")
	if m2 then
		for _, f in ipairs(m2.fields) do res.api["via.render.Mesh"].fields[#res.api["via.render.Mesh"].fields+1] = f end
		for _, mm in ipairs(m2.methods) do res.api["via.render.Mesh"].methods[#res.api["via.render.Mesh"].methods+1] = mm end
	end

	-- 拿到角色构建器上的 meshes
	local cb = be and get_field(be, "_CharacterBuilder")
	local meshes = cb and get_field(cb, "_Meshes")
	local mesh_list = {}
	if meshes then
		local ok, iter = pcall(function() return meshes:call("System.Collections.IEnumerable.GetEnumerator()") end)
		if ok and iter then
			local n = 0
			while n < 40 do
				local okm, more = pcall(function() return iter:MoveNext() end)
				if not okm or more == false then break end
				local cur; pcall(function() cur = iter._current end)
				if cur == nil then break end
				local v; pcall(function() v = cur.value end)
				if v then mesh_list[#mesh_list+1] = v end
				n = n + 1
			end
		end
	end
	res.mesh_count = #mesh_list

	-- 对每个 mesh 试各种取骨架的路子
	for i, mesh in ipairs(mesh_list) do
		if i > 4 then break end
		local rec = { type = tname(mesh) }
		for _, m in ipairs({ "get_Skeleton", "getJoint", "get_Joint", "get_Bones", "get_BoundingBox", "get_Bounds", "get_Mesh" }) do
			local v = try_call(mesh, m)
			rec[m] = v and (tname(v) or type(v)) or nil
		end
		local sk = try_call(mesh, "get_Skeleton")
		if sk ~= nil then
			rec.skeleton_type = tname(sk)
			for _, m in ipairs({ "get_Joints", "get_Joint", "get_JointCount", "get_NumJoints" }) do
				local v = try_call(sk, m)
				rec["sk_" .. m] = v and (tname(v) or type(v)) or nil
			end
			local joints = try_call(sk, "get_Joints")
			local cnt = try_call(sk, "get_JointCount") or try_call(sk, "get_NumJoints")
			if type(cnt) ~= "number" and joints and joints.get_size then
				local okc, c2 = pcall(function() return joints:get_size() end)
				if okc then cnt = c2 end
			end
			rec.joint_count = cnt
			if joints and type(cnt) == "number" then
				for j = 0, math.min(cnt, 260) - 1 do
					local jt; pcall(function() jt = joints[j] end)
					if jt == nil then break end
					local rec2 = { mesh = i - 1, name = try_call(jt, "get_Name"), hash = try_call(jt, "get_NameHash") }
					for _, m in ipairs({ "get_WorldMatrix", "get_LocalMatrix", "get_Matrix", "get_GlobalMatrix" }) do
						local v = try_call(jt, m)
						if v ~= nil then
							rec2[m] = { s = mat_scale(v), p = mat_pos(v) }
						end
					end
					res.joints[#res.joints+1] = rec2
				end
			end
		end
		res.tries[#res.tries+1] = rec
	end

	-- 当前编辑值
	local vals = ctx and get_field(ctx, "_EditValues")
	if vals and vals.get_size then
		res.edit_values = {}
		for i = 0, vals:get_size() - 1 do
			local ev = vals[i]
			if ev then
				local h, v = get_field(ev, "_EditKeyHash"), get_field(ev, "_Value")
				if type(h) == "number" and v ~= nil and math.abs(v) > 0.001 then
					res.edit_values[#res.edit_values+1] = { hash = h, value = v }
				end
			end
		end
	end

	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = "done", joints = #res.joints, meshes = res.mesh_count })
	status_text = "DONE api dump / 关节 " .. tostring(#res.joints)
	status_color = 0xff66ff66
	print("[dd2_joint_api] ok joints=" .. tostring(#res.joints))
	return nil
end

re.on_frame(function()
	local d9 = false
	pcall(function() d9 = reframework:is_key_down(0x78) == true end)
	if d9 and not f9_down then
		armed = true
		phase = 1
		wait_frames = 0
		status_text = "set height -> waiting"
		status_color = 0xffffff66
	end
	f9_down = d9

	if armed and not done then
		local preview, be, ctx = find_editor()
		if preview == nil then
			status_text = "no preview model"
			status_color = 0xffff6666
		else
			if phase == 1 then
				set_height(be, ctx)
				phase = 2
				wait_frames = 0
			elseif phase == 2 then
				wait_frames = wait_frames + 1
				if wait_frames > 40 then
					done = true
					pcall(grab, preview, be, ctx)
				end
			end
		end
	end

	if status_text then
		pcall(function() draw.text(status_text, 60, 80, status_color) end)
	end
end)

re.on_draw_ui(function()
	if not imgui then return end
	imgui.text("MME joint api probe")
	imgui.text(done and "done" or (armed and "running..." or "F9 = dump (sets height to max)"))
end)
