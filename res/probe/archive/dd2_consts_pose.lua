-- MME 探针 #30：① 全局 edit 值常量（EditValDef/Min/Max 等）② 从 get_Joints() 读姿势
--
-- 背景：
--   #29 拿到 192 个关节（get_Joints），但姿势递归只到 1 个节点，名字还是 nil。
--   #29 的 define_statics 里出现 EditValDef / EditValMin / EditValMax（Int32），但没读值。
--   已知：35 条体型 + 55 条脸部 MinRatio/MaxRatio 全是 -1/+1；23 条实测 value/ratio = 100。
--
-- 用法：捏人界面 → Reset Scripts → F9
-- 输出：reframework/data/dd2_consts_pose.json

local OUT = "dd2_consts_pose.json"
local STATE = "dd2_consts_pose_state.json"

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

local function arr_list(arr, max_n)
	local out = {}
	if arr == nil then return out end
	local n
	pcall(function() n = arr:get_size() end)
	if type(n) ~= "number" then pcall(function() n = arr:get_Count() end) end
	if type(n) ~= "number" then pcall(function() n = arr:get_Length() end) end
	if type(n) ~= "number" then
		local ok, it = pcall(function() return arr:call("System.Collections.IEnumerable.GetEnumerator()") end)
		if ok and it then
			for _ = 1, (max_n or 400) do
				local okm, more = pcall(function() return it:MoveNext() end)
				if not okm or more == false then break end
				local cur; pcall(function() cur = it._current end)
				if cur == nil then break end
				out[#out + 1] = cur
			end
		end
		return out
	end
	for i = 0, math.min(n, max_n or 400) - 1 do
		local v; pcall(function() v = arr[i] end)
		if v ~= nil then out[#out + 1] = v end
	end
	return out
end

-- 所有数值型静态字段的「值」
local function static_numbers(type_name)
	local out, err = {}, nil
	local ok, td = pcall(function() return sdk.find_type_definition(type_name) end)
	if not ok or td == nil then return out, "type_missing" end
	local okf, fs = pcall(function() return td:get_fields() end)
	if not okf or fs == nil then return out, "no_fields" end
	for _, f in ipairs(fs) do
		local n, t, st
		pcall(function() n = f:get_name() end)
		pcall(function() t = f:get_type():get_full_name() end)
		pcall(function() st = f:is_static() end)
		if n and st and t and (t == "System.Int32" or t == "System.Single" or t == "System.Byte" or t == "System.SByte") then
			local v
			pcall(function() v = f:get_data(nil) end)
			if v == nil then pcall(function() v = f:get_data() end) end
			if v ~= nil then out[n] = v end
		end
	end
	return out, err
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), pose = {} }
	res.consts = static_numbers("app.CharacterEditDefine")

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl == nil then return "no_ctrl" end
	local me = get_field(ctrl, "<ModelEditor>k__BackingField") or get_field(ctrl, "ModelEditor")
	local preview = me and try_call(me, "get_PreviewModelObj")
	if preview == nil then return "no_preview" end
	local be = try_call(preview, "getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
	if be == nil then return "no_body_editor" end
	local go = try_call(be, "get_GameObject") or get_field(be, "_GameObject")
	local root = go and (try_call(go, "get_Transform") or get_field(go, "_Transform"))
	if root == nil then return "no_transform" end

	local joints = arr_list(try_call(root, "get_Joints"), 400)
	res.joints_count = #joints
	res.joint_type = joints[1] and tname(joints[1]) or nil

	for _, j in ipairs(joints) do
		local name
		pcall(function() name = j:call("get_Name") end)
		if name == nil then pcall(function() name = j.Name end) end
		pcall(function() name = j:call("get_JointName") end)
		res.pose[#res.pose + 1] = {
			name = name,
			p = vec_of(try_call(j, "get_LocalPosition")),
			q = vec_of(try_call(j, "get_LocalRotation")),
			s = vec_of(try_call(j, "get_LocalScale")),
		}
	end
	res.pose_named = 0
	for _, b in ipairs(res.pose) do if b.name then res.pose_named = res.pose_named + 1 end end

	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = "done", joints = #joints, named = res.pose_named,
		consts = (function() local n = 0; for _ in pairs(res.consts) do n = n + 1 end; return n end)() })
	status_text = "DONE 关节 " .. tostring(#joints) .. "（带名 " .. tostring(res.pose_named) .. "）/ 常量 "
		.. tostring((function() local n = 0; for _ in pairs(res.consts) do n = n + 1 end; return n end)()) .. " 个"
	status_color = 0xff66ff66
	print("[dd2_consts_pose] joints=" .. tostring(#joints) .. " named=" .. tostring(res.pose_named))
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
	imgui.text("MME consts + pose")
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
		print("[dd2_consts_pose] " .. err)
	end
end)
