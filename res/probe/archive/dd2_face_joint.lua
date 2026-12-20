-- MME 探针 #10：把「脸部位置」那个关节的真实名字抓出来
--
-- 已知（探针 #9 实测）：
--   滑块 3546631858 = Face_General_Face__Up__1__Down（Face Up / Down）
--   它只影响 1 个关节：joint hash 477866786，纯位移
--       +100 → t.y = -0.004481   -100 → t.y = +0.007484
--   但我们 389 个骨名里没有一个 murmur 到 477866786，所以需要从引擎对象上直接读名字
--
-- 输出：reframework/data/dd2_face_joint.json
-- 用法：捏人「详细编辑」→ Reset Scripts → F9

local OUT = "dd2_face_joint.json"
local STATE = "dd2_face_joint_state.json"
local TARGET = 477866786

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
	-- 注意：闭包不是 vararg 函数，不能直接用 `...`（否则 sol 报
	-- "cannot use '...' outside a vararg function"），先存成表
	local args = { ... }
	local n = select("#", ...)
	local ok, v = pcall(function()
		return obj:call(name, unpack(args, 1, n))
	end)
	if ok then return v end
	return nil
end

-- 把一个 via.Joint 身上能读到的标识都试一遍
local function joint_identity(j)
	if j == nil then return nil end
	local out = { type = tname(j) }
	out.tostring = try_call(j, "ToString")
	-- 常见入口
	for _, m in ipairs({ "get_Name", "get_NameHash", "get_Hash", "get_JointNameHash", "get_Index" }) do
		local v = try_call(j, m)
		if v ~= nil and type(v) ~= "userdata" then out[m] = v end
	end
	-- 走 Transform → GameObject 名字
	local tr = try_call(j, "get_Transform") or get_field(j, "Transform")
	if tr ~= nil then
		out.transform_type = tname(tr)
		local go = try_call(tr, "get_GameObject")
		if go ~= nil then
			out.gameobject_name = try_call(go, "get_Name")
			local go2 = go
			local parent = try_call(go2, "get_Parent")
			if parent ~= nil then out.parent_name = try_call(parent, "get_Name") end
		end
		local name = try_call(tr, "get_Name")
		if name ~= nil then out.transform_name = name end
	end
	return out
end

local function dict_pairs(dict, max_items)
	local out = {}
	if dict == nil then return out end
	local ok, iter = pcall(function() return dict:call("System.Collections.IEnumerable.GetEnumerator()") end)
	if not ok or iter == nil then return out end
	local n = 0
	while n < (max_items or 500) do
		local okm, more = pcall(function() return iter:MoveNext() end)
		if not okm or more == false then break end
		local cur
		pcall(function() cur = iter._current end)
		if cur == nil then break end
		local k, v
		pcall(function() k = cur.key end)
		pcall(function() v = cur.value end)
		n = n + 1
		out[n] = { k = k, v = v }
	end
	return out
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), target = TARGET }

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	local model_editor = ctrl and ctrl:call("get_ModelEditor") or nil
	local preview = model_editor and model_editor:call("get_PreviewModelObj") or nil
	local be = preview and preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor")) or nil
	local cb = be and get_field(be, "_CharacterBuilder") or nil
	if cb == nil then return "no_builder" end

	-- EyeProtrusionControl 上那个 FacePosition 混合关节就是 477866786
	local epc = get_field(cb, "<EyeProtrusionControl>k__BackingField")
	if epc == nil then epc = get_field(cb, "EyeProtrusionControl") end
	if epc ~= nil then
		res.epc_type = tname(epc)
		res.face_position_hash = get_field(epc, "FaceTargetFacePositionHash")
		res.face_position_joint = joint_identity(get_field(epc, "_FacePositionBlendJoint"))
	end

	-- 顺带：EditCheekCorrection 里的 HeadJoint（已知 3430261757），用来交叉验证这套读法
	local ecc = get_field(cb, "<EditCheekCorrection>k__BackingField")
	if ecc == nil then ecc = get_field(cb, "EditCheekCorrection") end
	if ecc ~= nil then
		res.head_joint_hash = get_field(ecc, "HeadJointHash")
		res.head_joint = joint_identity(get_field(ecc, "_HeadJoint"))
	end

	-- 混合目标对象下面挂的骨（名字一般就是关节名）
	local blend = get_field(cb, "<FacialBlendTarget>k__BackingField")
	if blend ~= nil then
		res.blend_target_name = try_call(blend, "get_Name")
		local tr = try_call(blend, "getComponent(System.Type)", sdk.typeof("via.Transform"))
		if tr ~= nil then
			res.blend_children = {}
			local n = 0
			pcall(function()
				local c = tr:call("get_Child")
				while c ~= nil and n < 200 do
					local go = c:call("get_GameObject")
					res.blend_children[#res.blend_children + 1] = go and go:call("get_Name") or "?"
					c = c:call("get_Next")
					n = n + 1
				end
			end)
		end
	end

	-- 头部网格的骨名表（如果有暴露）
	local hm = get_field(cb, "<HeadMesh>k__BackingField")
	if hm ~= nil then
		res.head_mesh_type = tname(hm)
		local sk = try_call(hm, "get_Skeleton")
		res.head_mesh_skeleton_type = sk and tname(sk) or nil
	end

	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = "done",
		joint_type = res.face_position_joint and res.face_position_joint.type or nil,
		name = res.face_position_joint and (res.face_position_joint.gameobject_name or res.face_position_joint.transform_name) or nil })
	status_text = "DONE joint probe"
	status_color = 0xff66ff66
	print("[dd2_face_joint] ok")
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
	imgui.text("MME face joint probe")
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
		print("[dd2_face_joint] " .. err)
	end
end)
