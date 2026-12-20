-- MME 探针 #31：读姿势（已知可用的 getJointByName 路径）+ dump via.Joint 的真实方法名
--
-- 背景：#30 用 get_Joints() 拿到 192 个 via.Joint，但 name / LocalPosition / LocalRotation / LocalScale 全 nil。
--       归档探针 dd2_body_pose.lua 用 root:getJointByName(name) 是成功过的（127 根）。
--       本探针：① 列 via.Joint 的字段/方法，确认真实访问器名；② 用 getJointByName 逐名读姿势。
--
-- 名字来源：reframework/data/body-sliders.json 里所有 joints 出现的骨名（该文件已在游戏 data 目录）。
--
-- 用法：捏人界面 → Reset Scripts → F9
-- 输出：reframework/data/dd2_pose2.json

local OUT = "dd2_pose2.json"
local STATE = "dd2_pose2_state.json"
local SLIDERS = "body-sliders.json"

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

local function api_of(type_name)
	local ok, td = pcall(function() return sdk.find_type_definition(type_name) end)
	if not ok or td == nil then return { name = type_name, missing = true } end
	local out = { name = type_name, methods = {}, fields = {} }
	local okm, ms = pcall(function() return td:get_methods() end)
	if okm and ms then
		for _, m in ipairs(ms) do
			local n, r, ps = nil, nil, {}
			pcall(function() n = m:get_name() end)
			pcall(function() r = m:get_return_type():get_full_name() end)
			pcall(function()
				for _, p in ipairs(m:get_param_types() or {}) do ps[#ps + 1] = p:get_full_name() end
			end)
			if n and (n:find("Local", 1, true) or n:find("Name", 1, true) or n:find("Scale", 1, true)
				or n:find("Rotation", 1, true) or n:find("Position", 1, true) or n:find("World", 1, true)) then
				out.methods[#out.methods + 1] = { n = n, ret = r, ps = ps }
			end
		end
	end
	local okf, fs = pcall(function() return td:get_fields() end)
	if okf and fs then
		for _, f in ipairs(fs) do
			local n, t
			pcall(function() n = f:get_name() end)
			pcall(function() t = f:get_type():get_full_name() end)
			if n then out.fields[#out.fields + 1] = { n = n, t = t } end
		end
	end
	return out
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), pose = {}, api = {} }
	res.api["via.Joint"] = api_of("via.Joint")

	-- 名字清单
	local names, seen = {}, {}
	local defs = json.load_file(SLIDERS)
	if defs and defs.sliders then
		for _, s in ipairs(defs.sliders) do
			for _, g in ipairs({ "M", "F" }) do
				for _, j in ipairs(s.joints and s.joints[g] or {}) do
					if j.name and not seen[j.name] then seen[j.name] = true; names[#names + 1] = j.name end
				end
			end
		end
	end
	res.name_count = #names
	if #names == 0 then return "no_names" end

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

	for _, name in ipairs(names) do
		local joint
		pcall(function() joint = root:getJointByName(name) end)
		if joint ~= nil then
			res.pose[#res.pose + 1] = {
				name = name,
				p = vec_of(try_call(joint, "get_LocalPosition")),
				q = vec_of(try_call(joint, "get_LocalRotation")),
				s = vec_of(try_call(joint, "get_LocalScale")),
				wp = vec_of(try_call(joint, "get_Position")),
				ws = vec_of(try_call(joint, "get_Scale")),
			}
		end
	end

	local okp = 0
	for _, b in ipairs(res.pose) do if b.p and b.q and b.s then okp = okp + 1 end end
	res.pose_ok = okp

	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = "done", names = #names, pose = #res.pose, with_trs = okp })
	status_text = "DONE 名字 " .. tostring(#names) .. " / 命中关节 " .. tostring(#res.pose)
		.. " / 带 TRS " .. tostring(okp)
	status_color = 0xff66ff66
	print("[dd2_pose2] names=" .. tostring(#names) .. " hits=" .. tostring(#res.pose) .. " trs=" .. tostring(okp))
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
	imgui.text("MME pose v2")
	imgui.text(done and "done" or (armed and "running..." or "F9 = dump pose"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_pose2] " .. err)
	end
end)
