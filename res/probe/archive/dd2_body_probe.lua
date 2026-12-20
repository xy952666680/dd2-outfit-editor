-- MME 体型探针: 从捏人界面导出 BodyEditor 的编辑表 / 当前值 / 骨骼 rest 姿态
-- 输出：reframework/data/dd2_body_probe.json
--       reframework/data/dd2_body_probe_state.json
-- 只读，不改角色、不 hook 应用函数；先拿到运行时结构，再决定下一步 hook。
--
-- 用法：把本文件放进 reframework/autorun/，进游戏 → 捏人界面（Modify Appearance），
--       打开一次“Detailed Customization”让 BodyEditor 生效；脚本会自动落盘。

local OUT = "dd2_body_probe.json"
local STATE = "dd2_body_probe_state.json"

local function report(stage, extra)
	extra = extra or {}
	extra.ok = false
	extra.stage = stage
	extra.at = os.date("%Y-%m-%d %H:%M:%S")
	pcall(function() json.dump_file(STATE, extra) end)
	print("[dd2_body_probe] " .. tostring(stage))
end

local function ok_report(extra)
	extra = extra or {}
	extra.ok = true
	extra.stage = "ok"
	extra.at = os.date("%Y-%m-%d %H:%M:%S")
	pcall(function() json.dump_file(STATE, extra) end)
end

local function tname(v)
	local ok, t = pcall(function() return v:get_type_definition():get_full_name() end)
	if ok then return t end
	return nil
end

local function is_managed(v)
	if v == nil then return false end
	local ok, r = pcall(function() return v:get_type_definition() ~= nil end)
	return ok and r
end

local function primitive(v)
	local tv = type(v)
	if tv == "nil" or tv == "boolean" or tv == "number" or tv == "string" then return v end
	return nil
end

local function get_field(obj, name)
	local ok, v = pcall(function() return obj[name] end)
	if ok and v ~= nil then return v end
	local ok2, v2 = pcall(function() return obj:get_field(name) end)
	if ok2 then return v2 end
	return nil
end

local function array_len(v)
	if v == nil then return nil end
	local ok, n = pcall(function() return v:get_size() end)
	if ok and type(n) == "number" then return n, "array" end
	local ok2, n2 = pcall(function() return v:get_Count() end)
	if ok2 and type(n2) == "number" then return n2, "list" end
	return nil
end

local function array_get(v, i, kind)
	if kind == "array" then
		local ok, e = pcall(function() return v[i] end)
		if ok then return e end
		local ok2, e2 = pcall(function() return v:get_element(i) end)
		if ok2 then return e2 end
	elseif kind == "list" then
		local ok, e = pcall(function() return v:get_Item(i) end)
		if ok then return e end
	end
	return nil
end

-- 通用对象 -> Lua table。只做读操作；数组/List 有元素上限，避免把整棵场景拖进来。
local function dump_value(v, depth, seen)
	if v == nil then return nil end
	local p = primitive(v)
	if p ~= nil then return p end

	local tn = tname(v)
	if tn == nil then
		local ok, s = pcall(tostring, v)
		return ok and s or "<unreadable>"
	end

	if seen[tn] == nil then seen[tn] = 0 end
	seen[tn] = seen[tn] + 1
	if seen[tn] > 400 then return "<too-many:" .. tn .. ">" end

	local n, kind = array_len(v)
	if n ~= nil then
		local out = { __type = tn }
		for i = 0, math.min(n, 300) - 1 do
			out[#out + 1] = dump_value(array_get(v, i, kind), depth - 1, seen)
		end
		if n > 300 then out.__truncated = n - 300 end
		return out
	end

	if type(v) == "table" then
		local out = {}
		for k, x in pairs(v) do out[k] = dump_value(x, depth - 1, seen) end
		return out
	end

	local out = { __type = tn }
	if depth <= 0 then return out end

	local okf, fields = pcall(function() return v:get_type_definition():get_fields() end)
	if not okf or fields == nil then
		local ok, s = pcall(tostring, v)
		out.__value = ok and s or nil
		return out
	end

	for _, field in ipairs(fields) do
		local okst, is_static = pcall(function() return field:is_static() end)
		if okst and not is_static then
			local name = "?"
			pcall(function() name = field:get_name() end)
			local ft = nil
			pcall(function() ft = field:get_type():get_full_name() end)

			-- 捏人里有一个巨大的 HierarchySlider，导出来没有意义；按类型名跳过。
			if ft == nil or not ft:find("HierarchySlider") then
				local okv, val = pcall(function() return field:get_data(v) end)
				if not okv then okv, val = pcall(function() return v[name] end) end
				if okv and val ~= nil then
					out[name] = dump_value(val, depth - 1, seen)
				end
			end
		end
	end
	return out
end

local function type_inventory(name)
	local t = sdk.find_type_definition(name)
	if t == nil then return { missing = true } end
	local res = { name = t:get_full_name(), fields = {}, methods = {} }
	for _, f in ipairs(t:get_fields()) do
		local fn, ft = "?", nil
		pcall(function() fn = f:get_name() end)
		pcall(function() ft = f:get_type():get_full_name() end)
		res.fields[#res.fields + 1] = { name = fn, type = ft, static = f:is_static() }
	end
	for _, m in ipairs(t:get_methods()) do
		local mn = "?"
		pcall(function() mn = m:get_name() end)
		res.methods[#res.methods + 1] = mn
	end
	return res
end

-- 骨骼树：via.Transform 用 get_Child / get_Next 遍历（CharacterManager 同款）。
local function dump_bones(root)
	local out = { nodes = {}, truncated = false }
	local budget = 1200

	local function pos_of(node, method)
		local ok, v = pcall(function() return node:call(method) end)
		if not ok or v == nil then return nil end
		return dump_value(v, 2, {})
	end

	local function walk(node, depth, parent)
		if node == nil or budget <= 0 then return nil end
		budget = budget - 1

		local item = { depth = depth }
		pcall(function() item.name = node:call("get_GameObject"):call("get_Name") end)
		item.local_pos = pos_of(node, "get_LocalPosition")
		item.local_rot = pos_of(node, "get_LocalRotation")
		item.local_scale = pos_of(node, "get_LocalScale")
		item.world_pos = pos_of(node, "get_position")
		item.world_rot = pos_of(node, "get_rotation")
		item.children = {}
		out.nodes[#out.nodes + 1] = item

		local okc, child = pcall(function() return node:call("get_Child") end)
		if okc and child ~= nil then
			local guard = 0
			while child ~= nil and guard < 64 do
				guard = guard + 1
				walk(child, depth + 1, node)
				local okn, nxt = pcall(function() return child:call("get_Next") end)
				if not okn then break end
				child = nxt
			end
		end
		if depth > 16 then out.truncated = true end
	end

	walk(root, 0, nil)
	if budget <= 0 then out.truncated = true end
	return out
end

local ticks, done = 0, false

re.on_application_entry("UpdateBehavior", function()
	if done then return end
	ticks = ticks + 1
	if ticks % 60 ~= 0 then return end

	local gui = sdk.get_managed_singleton("app.GuiManager")
	if gui == nil then
		if ticks >= 7200 then report("no_gui_manager") end
		return
	end

	local ctrl = get_field(gui, "_CharaEditCtrl")
	if ctrl == nil then
		if ticks >= 7200 then report("no_chara_edit_ctrl") end
		return
	end

	local model_editor = nil
	pcall(function() model_editor = ctrl:call("get_ModelEditor") end)
	if model_editor == nil then
		if ticks >= 7200 then report("no_model_editor") end
		return
	end

	local preview = nil
	pcall(function() preview = model_editor:call("get_PreviewModelObj") end)
	if preview == nil then
		if ticks >= 7200 then report("no_preview_model") end
		return
	end

	local body_editor = nil
	pcall(function() body_editor = preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor")) end)
	if body_editor == nil then
		if ticks >= 7200 then report("no_body_editor") end
		return
	end

	local res = {
		at = os.date("%Y-%m-%d %H:%M:%S"),
		preview = {},
		body_editor = {},
		body_edit_context = nil,
		pretender_context = nil,
		bones = nil,
		types = {},
	}

	pcall(function() res.preview.name = preview:call("get_Name") end)
	pcall(function() res.preview.type = tname(preview) end)
	pcall(function() res.preview.gender = dump_value(get_field(body_editor, "_PrevGender"), 3, {}) end)

	local be_fields = {}
	for _, f in ipairs(body_editor:get_type_definition():get_fields()) do
		local name, ft = "?", nil
		pcall(function() name = f:get_name() end)
		pcall(function() ft = f:get_type():get_full_name() end)
		local entry = { name = name, type = ft, static = f:is_static() }
		if not entry.static then
			local okv, val = pcall(function() return f:get_data(body_editor) end)
			if okv then
				local p = primitive(val)
				if p ~= nil then entry.value = p end
			end
		end
		be_fields[#be_fields + 1] = entry
	end

	local be_methods = {}
	for _, m in ipairs(body_editor:get_type_definition():get_methods()) do
		local mn = "?"
		pcall(function() mn = m:get_name() end)
		be_methods[#be_methods + 1] = mn
	end

	res.body_editor = { fields = be_fields, methods = be_methods }

	pcall(function() res.body_edit_context = dump_value(get_field(body_editor, "_BodyEditContext"), 6, {}) end)
	pcall(function() res.pretender_context = dump_value(get_field(body_editor, "_PretenderContext"), 4, {}) end)

	-- BodyEditTable 也可能挂在 CharacterEditManager 上（样式表就是这样拿的）；
	-- 把名字/类型里带 Body / EditTable 的字段一并捞出来，避免漏掉真正的表对象。
	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	if mgr ~= nil then
		local mf = {}
		for _, f in ipairs(mgr:get_type_definition():get_fields()) do
			local name, ft = "?", nil
			pcall(function() name = f:get_name() end)
			pcall(function() ft = f:get_type():get_full_name() end)
			local entry = { name = name, type = ft, static = f:is_static() }
			mf[#mf + 1] = entry
			local key = (name or "") .. "|" .. (ft or "")
			if key:find("Body") or key:find("EditTable") or key:find("BodyEdit") then
				local okv, val = pcall(function() return f:get_data(mgr) end)
				if okv and val ~= nil then
					res["manager_" .. name] = dump_value(val, 7, {})
				end
			end
		end
		res.manager = { fields = mf }
		res.types["app.CharacterEditManager"] = type_inventory("app.CharacterEditManager")
	end

	for _, tn in ipairs({
		"app.BodyEditor",
		"app.BodyEditContext",
		"app.BodyEditContext.EditValue",
		"app.CharacterEditDefine.EditValue",
		"app.EditTable.EditData",
		"app.EditTable.JointEditData",
		"app.BodyScaleFormula",
		"app.charaedit.ch000.BodyEditValueClampTable",
		"app.charaedit.ch000.BodyEditInfluenceMapTable",
	}) do
		res.types[tn] = type_inventory(tn)
	end

	pcall(function()
		local root = preview:call("getComponent(System.Type)", sdk.typeof("via.Transform"))
		if root ~= nil then res.bones = dump_bones(root) end
	end)

	done = true
	local okdump = json.dump_file(OUT, res)
	local bone_count = res.bones and #res.bones.nodes or 0
	ok_report({ dumped = okdump, bones = bone_count })
	print("[dd2_body_probe] ok bones=" .. tostring(bone_count))
end)
