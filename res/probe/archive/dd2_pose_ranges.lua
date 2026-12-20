-- MME 探针 #29：修两件 #28 没做成的事
--
-- 1) 姿势：`get_ChildCount` 不存在（#28 只读到根节点 1 个）。
--    改用接口清单里真实存在的：get_Children / get_Joints / get_Child。
-- 2) 每条滑块的 Min/Max：FusionValue 的 MinValue/MaxValue 是 nil，只有 MinRatio/MaxRatio(=±1)。
--    改用 app.BodyEditor.calcEditValueClamp(hash, value, fv) 让游戏自己填，再读 fv 的字段。
--
-- 另外把 app.CharacterEditDefine 的静态字段（含类型）全列出来，找 EditValueData[] 之类的定义表。
--
-- 用法：捏人界面 → Reset Scripts → F9
-- 输出：reframework/data/dd2_pose_ranges.json

local OUT = "dd2_pose_ranges.json"
local STATE = "dd2_pose_ranges_state.json"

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
	if type(n) ~= "number" then
		-- 可能是 C# 数组：用 get_Length
		pcall(function() n = arr:get_Length() end)
	end
	if type(n) ~= "number" then
		local ok, it = pcall(function() return arr:call("System.Collections.IEnumerable.GetEnumerator()") end)
		if ok and it then
			for _ = 1, (max_n or 600) do
				local okm, more = pcall(function() return it:MoveNext() end)
				if not okm or more == false then break end
				local cur; pcall(function() cur = it._current end)
				if cur == nil then break end
				out[#out + 1] = cur
			end
		end
		return out
	end
	for i = 0, math.min(n, max_n or 600) - 1 do
		local v; pcall(function() v = arr[i] end)
		if v ~= nil then out[#out + 1] = v end
	end
	return out
end

local MAXN = 700
local function walk_children(t, out, depth)
	if t == nil or depth > 10 or #out >= MAXN then return end
	local name
	pcall(function() name = t:call("get_Name") end)
	if name == nil then pcall(function() name = t.Name end) end
	out[#out + 1] = {
		name = name, depth = depth,
		p = vec_of(try_call(t, "get_LocalPosition")),
		q = vec_of(try_call(t, "get_LocalRotation")),
		s = vec_of(try_call(t, "get_LocalScale")),
	}
	local kids = arr_list(try_call(t, "get_Children"), 64)
	for _, ch in ipairs(kids) do walk_children(ch, out, depth + 1) end
end

local FV = { "MinValue", "MaxValue", "DefaultValue", "MinRatio", "MaxRatio", "DefaultRatio",
	"_Value", "_Ratio", "RawValue", "ParentValue",
	"<Name>k__BackingField", "<DisplayName>k__BackingField", "<Hash>k__BackingField" }

local function read_fv(fv)
	local out = {}
	if fv == nil then return out end
	for _, n in ipairs(FV) do
		local v
		pcall(function() v = fv[n] end)
		if v == nil then pcall(function() v = fv:get_field(n) end) end
		if type(v) == "number" or type(v) == "string" then out[n] = v end
	end
	return out
end

local function dict_entries(dict, max_items)
	local out = {}
	if dict == nil then return out end
	local ok, iter = pcall(function() return dict:call("System.Collections.IEnumerable.GetEnumerator()") end)
	if not ok or iter == nil then return out end
	for _ = 1, (max_items or 200) do
		local okm, more = pcall(function() return iter:MoveNext() end)
		if not okm or more == false then break end
		local cur; pcall(function() cur = iter._current end)
		if cur == nil then break end
		local k, v
		pcall(function() k = cur.key end)
		pcall(function() v = cur.value end)
		if k == nil and v == nil then break end
		out[#out + 1] = { k = k, v = v }
	end
	return out
end

local function static_fields(type_name)
	local out = {}
	local ok, td = pcall(function() return sdk.find_type_definition(type_name) end)
	if not ok or td == nil then return out, "type_missing" end
	local okf, fs = pcall(function() return td:get_fields() end)
	if not okf or fs == nil then return out, "no_fields" end
	for _, f in ipairs(fs) do
		local n, t, st
		pcall(function() n = f:get_name() end)
		pcall(function() t = f:get_type():get_full_name() end)
		pcall(function() st = f:is_static() end)
		if n and st then out[#out + 1] = { n = n, t = t } end
	end
	return out, nil
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), pose = {}, body = {}, face = {} }

	res.define_statics = static_fields("app.CharacterEditDefine")

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl == nil then return "no_ctrl" end
	local me = get_field(ctrl, "<ModelEditor>k__BackingField") or get_field(ctrl, "ModelEditor")
	local preview = me and try_call(me, "get_PreviewModelObj")
	res.preview_type = preview and tname(preview) or nil

	-- 1) 姿势
	if preview == nil then
		res.pose_err = "no_preview"
	else
		local be = try_call(preview, "getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
		if be == nil then res.pose_err = "no_body_editor" end
		local go = be and (try_call(be, "get_GameObject") or get_field(be, "_GameObject"))
		local root = go and (try_call(go, "get_Transform") or get_field(go, "_Transform"))
		if root == nil then
			res.pose_err = "no_transform"
		else
			walk_children(root, res.pose, 0)
			res.pose_count = #res.pose
			-- 另一条路：get_Joints
			local joints = arr_list(try_call(root, "get_Joints"), MAXN)
			res.joints_count = #joints
			res.joint_names = {}
			for i, j in ipairs(joints) do
				if i <= 60 then
					local n; pcall(function() n = j:call("get_Name") end)
					res.joint_names[#res.joint_names + 1] = n or tname(j)
				end
			end
		end
	end

	-- 2) 范围：让游戏自己算 clamp
	local bodyDict = me and try_call(me, "getBodyEditValue")
	local faceDict = me and try_call(me, "getFaceEditValue")
	local be2 = preview and try_call(preview, "getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
	res.has_body_editor = (be2 ~= nil)

	local function fill(dict, into)
		for _, kv in ipairs(dict_entries(dict, 200)) do
			local rec = read_fv(kv.v)
			rec.hash_key = kv.k
			if be2 ~= nil then
				-- 用当前值调一次 calcEditValueClamp，看它会不会把 Min/Max 填上
				pcall(function() be2:call("calcEditValueClamp", kv.k, rec._Value or 0.0, kv.v) end)
				local after = read_fv(kv.v)
				rec.after_clamp = after
			end
			into[#into + 1] = rec
		end
	end
	fill(bodyDict, res.body)
	fill(faceDict, res.face)

	local ok = json.dump_file(OUT, res)
	local filled = 0
	for _, e in ipairs(res.body) do
		local a = e.after_clamp
		if a and (a.MinValue ~= nil or a.MaxValue ~= nil) then filled = filled + 1 end
	end
	write_state({ ok = ok, stage = "done", pose = res.pose_count or 0,
		joints = res.joints_count or 0, body = #res.body, face = #res.face, clamp_filled = filled })
	status_text = "DONE 姿势节点 " .. tostring(res.pose_count or 0)
		.. " / joints " .. tostring(res.joints_count or 0)
		.. " / 体型 " .. tostring(#res.body) .. "（clamp 后有范围 " .. tostring(filled) .. "）"
	status_color = 0xff66ff66
	print("[dd2_pose_ranges] pose=" .. tostring(res.pose_count) .. " clamp_filled=" .. tostring(filled))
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
	imgui.text("MME pose + ranges")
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
		print("[dd2_pose_ranges] " .. err)
	end
end)
