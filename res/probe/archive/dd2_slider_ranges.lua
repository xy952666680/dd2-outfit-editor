-- MME 探针 #28：读真实的滑块范围
--
-- 依据（探针 #27 的方法清单）：
--   app.GUIPreviewModelEditor.getBodyEditValue() -> Dictionary<UInt32, FusionValue>
--   app.GUIPreviewModelEditor.getFaceEditValue() -> Dictionary<UInt32, FusionValue>
--   app.CharacterEditDefine 静态字段：HeightDef / HeightMin / HeightMax / EditValDef (Int32)
--   app.CharacterEditDefine.FusionValue 字段：MinValue / MaxValue / DefaultValue / _Value / Name / DisplayName / Hash
--
-- 输出：reframework/data/dd2_slider_ranges.json
-- 用法：捏人界面 → Reset Scripts → F9

local OUT = "dd2_slider_ranges.json"
local STATE = "dd2_slider_ranges_state.json"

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

local function dict_pairs(dict, max_items)
	local out = {}
	if dict == nil then return out end
	local ok, iter = pcall(function() return dict:call("System.Collections.IEnumerable.GetEnumerator()") end)
	if not ok or iter == nil then return out end
	local n = 0
	while n < (max_items or 500) do
		local okm, more = pcall(function() return iter:MoveNext() end)
		if not okm or more == false then break end
		local cur; pcall(function() cur = iter._current end)
		if cur == nil then break end
		local k, v
		pcall(function() k = cur.key end)
		pcall(function() v = cur.value end)
		if k == nil and v == nil then break end
		n = n + 1
		out[n] = { k = k, v = v }
	end
	return out
end


-- 姿势：从预览模型的骨骼根节点递归读 Transform 的局部 TRS
local function vec_of(obj)
	if obj == nil then return nil end
	local x, y, z, w
	pcall(function() x = obj.x; y = obj.y; z = obj.z; w = obj.w end)
	if type(x) ~= "number" then return nil end
	if type(w) == "number" then return { x, y, z, w } end
	return { x, y, z }
end

local function walk_pose(t, out, depth)
	if t == nil or depth > 9 or #out > 600 then return end
	local name
	pcall(function() name = t:call("get_Name") end)
	if name == nil then pcall(function() name = t.Name end) end
	local rec = { name = name }
	local p, r, s
	pcall(function() p = t:call("get_LocalPosition") end)
	pcall(function() r = t:call("get_LocalRotation") end)
	pcall(function() s = t:call("get_LocalScale") end)
	rec.p, rec.q, rec.s = vec_of(p), vec_of(r), vec_of(s)
	out[#out + 1] = rec
	local cnt
	pcall(function() cnt = t:call("get_ChildCount") end)
	if type(cnt) ~= "number" then pcall(function() cnt = t.ChildCount end) end
	if type(cnt) ~= "number" then return end
	for i = 0, math.min(cnt, 64) - 1 do
		local ch
		pcall(function() ch = t:call("get_Child", i) end)
		if ch ~= nil then walk_pose(ch, out, depth + 1) end
	end
end

local function capture_pose(preview, res)
	if preview == nil then res.pose_err = "no_preview" return end
	local be = try_call(preview, "getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
	if be == nil then res.pose_err = "no_body_editor" return end
	local go = try_call(be, "get_GameObject") or get_field(be, "_GameObject")
	if go == nil then res.pose_err = "no_gameobject" return end
	local root = try_call(go, "get_Transform") or get_field(go, "_Transform")
	if root == nil then res.pose_err = "no_transform" return end
	res.pose = {}
	walk_pose(root, res.pose, 0)
	res.pose_count = #res.pose
end

-- 静态字段读取
local function static_ints(type_name, names)
	local out = {}
	local ok, td = pcall(function() return sdk.find_type_definition(type_name) end)
	if not ok or td == nil then return out, "type_missing" end
	for _, n in ipairs(names) do
		local v
		pcall(function() v = td:get_field(n):get_data(nil) end)
		if v == nil then pcall(function() v = td:get_field(n):get_data() end) end
		if v ~= nil then out[n] = v end
	end
	return out, nil
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), body = {}, face = {} }

	local consts, cerr = static_ints("app.CharacterEditDefine",
		{ "HeightDef", "HeightMin", "HeightMax", "EditValDef" })
	res.define_consts = consts
	res.define_consts_err = cerr

	-- 全局默认比率（静态字段）
	local ratios, rerr = static_ints("app.CharacterEditDefine.FusionValue",
		{ "DefaultRatio", "MinRatio", "MaxRatio" })
	res.ratio_defaults = ratios
	res.ratio_defaults_err = rerr

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl == nil then return "no_ctrl" end
	local me = get_field(ctrl, "<ModelEditor>k__BackingField") or get_field(ctrl, "ModelEditor")
	if me == nil then return "no_model_editor" end
	res.model_editor_type = tname(me)

	local bodyDict = try_call(me, "getBodyEditValue")
	res.body_dict_type = bodyDict and tname(bodyDict) or nil
	for _, kv in ipairs(dict_pairs(bodyDict, 200)) do
		local rec = read_fv(kv.v)
		rec.hash_key = kv.k
		res.body[#res.body + 1] = rec
	end

	-- 姿势（同一状态）
	local preview = try_call(me, "get_PreviewModelObj")
	res.preview_type = preview and tname(preview) or nil
	capture_pose(preview, res)

	local faceDict = try_call(me, "getFaceEditValue")
	for _, kv in ipairs(dict_pairs(faceDict, 200)) do
		local rec = read_fv(kv.v)
		rec.hash_key = kv.k
		res.face[#res.face + 1] = rec
	end

	local ok = json.dump_file(OUT, res)
	local has = 0
	for _, e in ipairs(res.body) do if e.MinValue and e.MaxValue then has = has + 1 end end
	write_state({ ok = ok, stage = (has > 0) and "done" or "no_range",
		body = #res.body, face = #res.face, with_range = has,
		pose = res.pose_count or 0, pose_err = res.pose_err })
	if has == 0 then
		status_text = "FAILED body=" .. tostring(#res.body) .. " 条但 Min/Max 全空"
		status_color = 0xffff6666
		print("[dd2_slider_ranges] FAILED body=" .. tostring(#res.body))
	else
		status_text = "DONE 体型 " .. tostring(#res.body) .. " 条（含范围）/ 脸部 " .. tostring(#res.face)
			.. " 条 / 姿势骨 " .. tostring(res.pose_count or 0)
		status_color = 0xff66ff66
		print("[dd2_slider_ranges] ok body=" .. tostring(#res.body))
	end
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
	imgui.text("MME slider ranges")
	imgui.text(done and "done" or (armed and "running..." or "F9 = read getBodyEditValue()"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_slider_ranges] " .. err)
	end
end)
