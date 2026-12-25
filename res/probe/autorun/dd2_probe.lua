-- DD2 捏人数据统一探针（合并版 v1）
-- ============================================================================
-- 一个文件替代原来的 29 个 dd2_body_* / dd2_face_* / dd2_pose_* / dd2_joint_* /
-- dd2_world_* / dd2_mesh_* / dd2_bbox* / dd2_creator_* / dd2_api_list /
-- dd2_edit_ranges* / dd2_fusion_* / dd2_slider_ranges / dd2_range_probe /
-- dd2_clamp_ranges（旧的都在 res/probe/archive/ 里，只作历史）
--
-- 设计：**同类型数据一次抓全，一个分类一个产物**。新增内容加在对应 grab_ 里，
--       不要再新开文件。
--
-- 按键（站在捏人「详细编辑」界面，Insert → Reset Scripts 后）：
--   F9   全量：body + face + pose + skeleton + creator（五份产物一次落盘）
--   F7   只抓 body       → dd2_body.json
--   F8   只抓 face       → dd2_face.json
--   F10  只抓 pose       → dd2_pose.json
--   F11  只抓 skeleton    → dd2_skeleton.json
--   F12  只抓 creator     → dd2_creator.json
--   F6   开/关「游戏下发值」hook（默认关；开着时改一次滑块，F9 会把游戏
--        真正算出来的每关节 TRS 一起带上）
--   F3/F4 **四段扫描录制**（基准数据集，按一次 F4 记一帧）：
--        ① 全最左 → ② 逐条到最右（正向累积）→ ③ 全最右 → ④ 逐条回最左（反向累积）
--        女 32 条 = 66 步 / 男 30 条 = 62 步；屏幕常驻提示「第 N 步 / 哪条 / 拖到哪」；
--        F2 跳过当前步、F3 中止
--        每帧记每骨的 local position / scale / **rotation**，外加 body 与 face 两份融合值
--        产物 dd2_body_trace_<性别>.json（每帧带 fusion 全量滑条值，标签用真实值不用假设值）
--   F5   单变量扫描（自动写 setEditValue 逐条 ±max；**只对缩放可信，位移要手拖**）
--
-- 产物目录 = reframework/data/（REF 的工作目录）
-- 状态文件 = dd2_probe_state.json（每次落盘写一行摘要，给外部脚本判完成用）
--
-- 为什么合并：以前「一个疑问一个探针」，同一个字段域被十几个文件各抓一遍，
--   autorun 里同时挂多个还会抢 F9。现在每类只留一份、字段取并集。
-- ============================================================================

local OUT = {
	body = "dd2_body.json",
	face = "dd2_face.json",
	pose = "dd2_pose.json",
	skeleton = "dd2_skeleton.json",
	creator = "dd2_creator.json",
	hooked = "dd2_body_hooked.json",
}
local STATE = "dd2_probe_state.json"

-- ---------------------------------------------------------------------------
-- 1. 公共库
-- ---------------------------------------------------------------------------

local function tname(v)
	if v == nil then return nil end
	local ok, t = pcall(function() return v:get_type_definition():get_full_name() end)
	return ok and t or nil
end

-- Lua 的 `...` 不是 upvalue：嵌套闭包里要用就得先收进表
local unpack_fn = table.unpack or unpack

local function try_call(obj, name, ...)
	if obj == nil then return nil end
	local args = { n = select("#", ...), ... }
	local ok, v = pcall(function() return obj:call(name, unpack_fn(args, 1, args.n)) end)
	if ok then return v end
	return nil
end

-- REF 里访问字段有时候是 obj.field、有时候只有 get_field()，两个都试
local function get_field(obj, name)
	if obj == nil then return nil end
	local ok, v = pcall(function() return obj[name] end)
	if ok and v ~= nil then return v end
	local ok2, v2 = pcall(function() return obj:get_field(name) end)
	if ok2 then return v2 end
	return nil
end

local function is_dict(v)
	local tn = tname(v)
	return tn ~= nil and tn:find("System.Collections.Generic.Dictionary") ~= nil
end

local function is_list(v)
	local tn = tname(v)
	if tn == nil then return false end
	if tn:find("System.Collections.Generic.List") then return true end
	if tn:find("System.Collections.Generic.HashSet") then return true end
	if tn:find("%[%]") then return true end
	if tn:find("System.Array") then return true end
	return false
end

local function list_count(v)
	local ok, n = pcall(function() return v:get_size() end)
	if not ok or type(n) ~= "number" then
		ok, n = pcall(function() return v:get_Count() end)
	end
	if not ok or type(n) ~= "number" then
		ok, n = pcall(function() return v:get_Length() end)
	end
	if not ok or type(n) ~= "number" then return nil end
	return n
end

local function list_get(v, i)
	local ok, e = pcall(function() return v[i] end)
	if not ok or e == nil then ok, e = pcall(function() return v:get_Item(i) end) end
	if not ok then return nil end
	return e
end

-- 字典逐项：返回 { {k=, v=}, ... }，用 IEnumerable 走，最兼容
local function dict_items(dict, max_items)
	local out = {}
	if dict == nil then return out end
	max_items = max_items or 4000
	local ok, iter = pcall(function()
		return dict:call("System.Collections.IEnumerable.GetEnumerator()")
	end)
	if not ok or iter == nil then return out end
	local n = 0
	while n < max_items do
		local okm, more = pcall(function() return iter:MoveNext() end)
		if not okm or more == false then break end
		local cur = nil
		pcall(function() cur = iter._current end)
		if cur == nil then break end
		local k, v = nil, nil
		pcall(function() k = cur.key end)
		pcall(function() v = cur.value end)
		if k == nil and v == nil then break end
		n = n + 1
		out[n] = { k = k, v = v }
	end
	return out
end

local function vec_of(v)
	if v == nil then return nil end
	local out, hit = {}, false
	for _, k in ipairs({ "x", "y", "z", "w" }) do
		local ok, c = pcall(function() return v[k] end)
		if ok and type(c) == "number" then out[k] = c; hit = true end
	end
	if hit then return out end
	return nil
end

-- 通用递归 dump。dict → {__type, entries=[{k,v}]}；list → {__type, items=[]}
-- 其它对象 → {__type, <字段名>=...}
local function dump(v, depth, seen)
	if v == nil then return nil end
	local tv = type(v)
	if tv == "nil" or tv == "boolean" or tv == "number" or tv == "string" then return v end

	local comp = vec_of(v)
	if comp then return comp end

	local tn = tname(v)
	if tn == nil then
		local ok, s = pcall(tostring, v)
		return (ok and s) or "<unreadable>"
	end
	seen = seen or {}
	seen[tn] = (seen[tn] or 0) + 1
	if seen[tn] > 3000 then return "<too-many:" .. tn .. ">" end

	if is_dict(v) then
		local out = { __type = tn, entries = {} }
		for _, kv in ipairs(dict_items(v, 3000)) do
			out.entries[#out.entries + 1] = {
				k = dump(kv.k, depth - 1, seen),
				v = depth > 0 and dump(kv.v, depth - 1, seen) or "<depth>",
			}
		end
		out.n = #out.entries
		return out
	end

	if is_list(v) then
		local out = { __type = tn, items = {} }
		local n = list_count(v)
		if n == nil then return out end
		local cap = math.min(n, 800)
		for i = 0, cap - 1 do
			out.items[#out.items + 1] = depth > 0 and dump(list_get(v, i), depth - 1, seen) or "<depth>"
		end
		out.n = n
		if n > cap then out.truncated = n - cap end
		return out
	end

	local out = { __type = tn }
	if depth <= 0 then return out end
	local okf, fields = pcall(function() return v:get_type_definition():get_fields() end)
	if not okf or fields == nil then return out end
	for _, f in ipairs(fields) do
		local name, ft = nil, nil
		pcall(function() name = f:get_name() end)
		pcall(function() ft = f:get_type():get_full_name() end)
		local okst, is_static = pcall(function() return f:is_static() end)
		if name and (not okst or not is_static) and (ft == nil or not ft:find("HierarchySlider")) then
			local okv, val = pcall(function() return f:get_data(v) end)
			if okv and val ~= nil then out[name] = dump(val, depth - 1, seen) end
		end
	end
	return out
end

-- 单个关节的 7 个字段（EditTable.JointEditData），带备用字段名
local function dump_joint(j)
	if j == nil then return nil end
	local out = {}
	local okf, fields = pcall(function() return j:get_type_definition():get_fields() end)
	if okf and fields then
		for _, f in ipairs(fields) do
			local name = nil
			pcall(function() name = f:get_name() end)
			if name then
				local okv, val = pcall(function() return f:get_data(j) end)
				if okv and val ~= nil then out[name] = dump(val, 2, {}) end
			end
		end
	end
	return out
end

-- 骨树：name + 形状哈希（和表里的 joint_hash 同一套），via.Transform 用 Child/Next 遍历
local function dump_bones(root)
	local nodes = {}
	if root == nil then return nodes end
	local function walk(t, depth)
		local guard = 0
		while t ~= nil and guard < 4096 do
			guard = guard + 1
			local name, hashed = nil, nil
			pcall(function() name = t:call("get_Name") end)
			if name == nil then pcall(function() name = tostring(t) end) end
			pcall(function()
				local sh = t:call("get_TransformID")
				if sh ~= nil then hashed = sh end
			end)
			nodes[#nodes + 1] = { name = name, hash = hashed, depth = depth }
			local child = nil
			pcall(function() child = t:call("get_Child") end)
			if child ~= nil then walk(child, depth + 1) end
			local nxt = nil
			pcall(function() nxt = t:call("get_Next") end)
			t = nxt
			if #nodes > 3000 then return end
		end
	end
	walk(root, 0)
	return nodes
end

-- 类型定义摘要：字段（名 + 类型）+ 方法（名 + 参数 + 返回）
local function typedef_info(full_name)
	local ok, td = pcall(function() return sdk.find_type_definition(full_name) end)
	if not ok or td == nil then return nil end
	local info = { fields = {}, methods = {} }
	local okf, fs = pcall(function() return td:get_fields() end)
	if okf and fs then
		for _, f in ipairs(fs) do
			local fn, ft = nil, nil
			pcall(function() fn = f:get_name() end)
			pcall(function() ft = f:get_type():get_full_name() end)
			if fn then info.fields[#info.fields + 1] = { n = fn, t = ft } end
		end
	end
	local okm, ms = pcall(function() return td:get_methods() end)
	if okm and ms then
		for _, m in ipairs(ms) do
			local mn, ret, ps = nil, nil, nil
			pcall(function() mn = m:get_name() end)
			pcall(function() ret = m:get_return_type():get_full_name() end)
			pcall(function()
				local params = m:get_param_types()
				if params then
					ps = {}
					for _, p in ipairs(params) do
						local okt, pt = pcall(function() return p:get_full_name() end)
						ps[#ps + 1] = (okt and pt) or "?"
					end
				end
			end)
			if mn then info.methods[#info.methods + 1] = { n = mn, p = ps, ret = ret } end
		end
	end
	return info
end

-- 枚举/静态常量：字段名 ↔ 值。用来把 hash 变成可读名字
local function enum_fields(full_name)
	local out = {}
	local ok, td = pcall(function() return sdk.find_type_definition(full_name) end)
	if not ok or td == nil then return out, "no_type" end
	local okf, fs = pcall(function() return td:get_fields() end)
	if not okf or fs == nil then return out, "no_fields" end
	for _, f in ipairs(fs) do
		local fn, fv = nil, nil
		pcall(function() fn = f:get_name() end)
		pcall(function() fv = f:get_data(nil) end)
		if fn and type(fv) == "number" and fn ~= "value__" then
			out[#out + 1] = { name = fn, hash = fv }
		end
	end
	if #out == 0 then return out, "no_fields" end
	return out, nil
end

-- 静态数值字段（EditValMin/Def/Max 这类）
local function static_numbers(full_name)
	local out = {}
	local ok, td = pcall(function() return sdk.find_type_definition(full_name) end)
	if not ok or td == nil then return out end
	local okf, fs = pcall(function() return td:get_fields() end)
	if not okf or fs == nil then return out end
	for _, f in ipairs(fs) do
		local fn, fv = nil, nil
		pcall(function() fn = f:get_name() end)
		pcall(function() fv = f:get_data(nil) end)
		if fn and type(fv) == "number" then out[fn] = fv end
	end
	return out
end

-- F6 hook 的产物（在 grab_body 里被读，所以先声明 local 作用域）
local hook_log = nil
local hook_err = nil

-- ---------------------------------------------------------------------------
-- 2. 捏人链条定位（所有 grab 共用这一处，别各写一遍）
--    gui → _CharaEditCtrl → ModelEditor → PreviewModelObj → BodyEditor
-- ---------------------------------------------------------------------------

local function locate()
	local L = {}
	local gui = sdk.get_managed_singleton("app.GuiManager")
	L.gui = gui
	L.ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	L.ctrl_type = tname(L.ctrl)
	L.model_editor = L.ctrl and (try_call(L.ctrl, "get_ModelEditor") or get_field(L.ctrl, "<ModelEditor>k__BackingField") or get_field(L.ctrl, "ModelEditor")) or nil
	L.model_editor_type = tname(L.model_editor)
	L.preview = L.model_editor and try_call(L.model_editor, "get_PreviewModelObj") or nil
	L.preview_type = tname(L.preview)
	L.body_editor = L.preview and try_call(L.preview, "getComponent(System.Type)", sdk.typeof("app.BodyEditor")) or nil
	if L.body_editor == nil and L.model_editor then
		L.body_editor = try_call(L.model_editor, "get_BodyEdit")
	end
	L.body_editor_type = tname(L.body_editor)
	L.ctx = L.body_editor and get_field(L.body_editor, "_BodyEditContext") or nil
	L.builder = L.body_editor and get_field(L.body_editor, "_CharacterBuilder") or nil
	if L.builder == nil and L.preview then
		L.builder = try_call(L.preview, "getComponent(System.Type)", sdk.typeof("app.CharacterBuilder"))
	end
	L.pretender_data = L.body_editor and get_field(L.body_editor, "_PretenderData") or nil
	L.pretender_ctx = L.body_editor and get_field(L.body_editor, "_PretenderContext") or nil
	local go = L.body_editor and (try_call(L.body_editor, "get_GameObject") or get_field(L.body_editor, "_GameObject")) or nil
	L.game_object = go
	L.root = go and (try_call(go, "get_Transform") or get_field(go, "_Transform")) or nil
	return L
end

-- 当前 _EditValues → { hash, value } 列表
local function edit_values_of(L)
	local out = {}
	local ctx = L and L.ctx or nil
	local vals = ctx and get_field(ctx, "_EditValues") or nil
	if vals == nil then return out end
	local n = list_count(vals)
	if n == nil then return out end
	for i = 0, n - 1 do
		local ev = list_get(vals, i)
		if ev ~= nil then
			local h = get_field(ev, "_EditKeyHash")
			local v = get_field(ev, "_Value")
			if type(h) == "number" then out[#out + 1] = { hash = h, value = v } end
		end
	end
	return out
end

-- ---------------------------------------------------------------------------
-- 3. 状态显示 / 落盘
-- ---------------------------------------------------------------------------

local status_text, status_color = nil, nil
local status_until = 0

local function say(text, color, seconds)
	status_text = text
	status_color = color or 0xffffff66
	status_until = os.clock() + (seconds or 6)
end

local function write_state(t)
	t.at = os.date("%Y-%m-%d %H:%M:%S")
	pcall(function() json.dump_file(STATE, t) end)
end

local function save(out_name, payload, tag)
	payload.at = os.date("%Y-%m-%d %H:%M:%S")
	payload.probe = "dd2_probe"
	local ok = false
	pcall(function() ok = json.dump_file(out_name, payload) end)
	write_state({ ok = ok, file = out_name, tag = tag })
	if ok then
		say("DONE  " .. tag .. " -> " .. out_name, 0xff66ff66, 8)
		print("[dd2_probe] " .. tag .. " ok -> " .. out_name)
	else
		say("SAVE FAILED  " .. out_name, 0xffff6666, 10)
	end
	return ok
end

-- ---------------------------------------------------------------------------
-- 4. grab_body —— 体型：滑块键 / 表本体 / 影响图 / 分组 / 值域 / 公式 / 权重 /
--                  当前值 / 骨名 / 类型定义 / 引擎算出的缩放组
--    合并自：body_edit_table, body_resolved, body_hook, body_scale_collect,
--            scale_delta, scale_formula_api, edit_ranges, edit_ranges2,
--            fusion_api, fusion_values, slider_ranges, range_probe, clamp_ranges
-- ---------------------------------------------------------------------------

local function grab_body()
	local res = { kind = "body" }
	local L = locate()
	res.locate = {
		ctrl = L.ctrl_type, model_editor = L.model_editor_type, preview = L.preview_type,
		body_editor = L.body_editor_type,
	}
	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	if mgr == nil then return nil, "no_edit_manager" end

	-- (1) 滑块键 ↔ 名字。两套空间都要：BodyEditID 是滑块本身，BodyScaleKey 是缩放组
	--      **BodyEditID 的命名空间只有 app::BodyEditID**（Enums_Internal.hpp:114112），
	--      写成 app.CharacterEditDefine.BodyEditID 会 err=no_type、整张名字表落空。
	res.body_edit_ids, res.body_edit_ids_err = enum_fields("app.BodyEditID")
	res.body_scale_keys, res.body_scale_keys_err = enum_fields("app.CharacterEditDefine.BodyScaleKey")
	res.consts = static_numbers("app.CharacterEditDefine")

	-- (2) 表本体：gender → **关节** → edit → {_JointNameHash,_Upper/Lower × T/R/S}
	--     方向别搞反：外层是 joint、内层才是 edit（老探针把这两层名字写反过一次）。
	local db = get_field(mgr, "_BodyEditJointDB")
	if db == nil then return nil, "no_body_edit_joint_db" end
	res.joint_db = { genders = {} }
	for _, gl in ipairs(dict_items(db, 8)) do
		local g = { gender = gl.k, joints = {} }
		for _, jl in ipairs(dict_items(gl.v, 400)) do
			local j = { joint_key = jl.k, edits = {} }
			for _, el in ipairs(dict_items(jl.v, 600)) do
				j.edits[#j.edits + 1] = { edit_key = el.k, data = dump_joint(el.v) }
			end
			g.joints[#g.joints + 1] = j
		end
		res.joint_db.genders[#res.joint_db.genders + 1] = g
	end

	-- (3) 影响图：gender → edit → joint → (vec2, vec2)。**这是「每个滑块管哪些骨」的权威表**
	res.influence = dump(get_field(mgr, "_BodyEditInfluenceMapDict"), 4)
	-- (4) 官方 UI 分组（四页签 + 父子关系）
	res.groups = dump(get_field(mgr, "_BodyEditGroupDB"), 6)
	-- (5) 每个关节的取值上下限
	res.clamps = dump(get_field(mgr, "_BodyEditValueClampDict"), 5)
	-- (6) 缩放公式（粗粒度：BodyScaleKey → joint 白名单）
	res.formula = dump(get_field(mgr, "<BodyScaleFormula>k__BackingField"), 6)
	-- (7) 肌肉权重
	res.weight = dump(get_field(mgr, "<Ch000BodyWeightData>k__BackingField"), 5)

	-- (8) 当前运行值
	res.edit_values = edit_values_of(L)

	-- (8b) 融合树：滑条之间的父子关系 + 默认值 + 范围 —— **「UI 值 → edit 值」这一层的唯一真相**。
	--      UI 上不显示默认值，_DefaultValue / _MinValue / _MaxValue 全在这棵树里
	--      （这也是「看不到默认值」的答案：不是 UI 没做，是我们从来没抓过这一层）。
	--      dump() 是反射式的、会自己枚举字段名，所以不必硬编码；旧版给 depth 3，
	--      子节点全落成 "<depth>" 空壳，只有 __type 能看。
	--      先让游戏把 Min/Max 填进 FusionValue（同 grab_pose 的做法），否则这三项可能是 0。
	if L.model_editor ~= nil then
		local body_dict = try_call(L.model_editor, "getBodyEditValue")
		if body_dict ~= nil then
			if L.body_editor ~= nil then
				for _, kv in ipairs(dict_items(body_dict, 64)) do
					if type(kv.k) == "number" and kv.v ~= nil then
						pcall(function() L.body_editor:call("calcEditValueClamp", kv.k, 0.0, kv.v) end)
					end
				end
			end
			res.body_fusion_tree = dump(body_dict, 7)
		end
	end

	-- (9) 骨名 ↔ 关节 hash（把表里的数字换成名字）
	if L.root ~= nil then res.bones = dump_bones(L.root) end

	-- (10) 引擎自己算出来的缩放组：BodyScaleFormula.collect(GameObject) → key → vec3
	if L.game_object ~= nil then
		local formula = get_field(mgr, "<BodyScaleFormula>k__BackingField")
		if formula ~= nil then
			local okc, dict = pcall(function()
				return formula:call("collect(via.GameObject)", L.game_object)
			end)
			if okc and dict ~= nil then res.scale_collect = dump(dict, 2) end
		end
	end

	-- (11) 类型定义（字段 + 方法签名），给"这东西到底怎么算"留证据
	res.typedefs = {}
	for _, ty in ipairs({
		"app.BodyEditContext", "app.BodyEditor", "app.CharacterEditManager",
		"app.charaedit.ch000.BodyWeightData", "app.EditTable.JointEditData",
		"app.CharacterEditDefine.FusionValue", "app.CharacterEditDefine.EditValue",
		"app.BodyScaleFormula", "app.BodyScaleFormula.Formula",
		"app.BodyScaleFormula.JointInfo", "app.CharacterBuilder",
		"app.charaedit.ch000.BodyEditInfluenceMap",
	}) do
		local info = typedef_info(ty)
		if info then res.typedefs[ty] = info end
	end

	-- (12) hook 期间游戏真正下发的每关节数值（F6 开过、且拖过滑块才有）
	if hook_log ~= nil and #(hook_log.samples or {}) > 0 then res.game_applied = hook_log end

	return res, nil
end

-- ---------------------------------------------------------------------------
-- 5. grab_face —— 脸部：表 / 分组 / 值域 / 影响图 / 公式 / 已解算值 / 面部关节
-- ---------------------------------------------------------------------------

local function grab_face()
	local res = { kind = "face" }
	local L = locate()
	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	if mgr == nil then return nil, "no_edit_manager" end

	res.face_joint_db = dump(get_field(mgr, "_FaceEditJointDB"), 5)
	res.face_sections = dump(get_field(mgr, "_FaceEditSections"), 4)
	res.face_clamp = dump(get_field(mgr, "_FaceEditValueClampDict"), 4)
	res.face_influence = dump(get_field(mgr, "_FaceEditInfluenceMapDict"), 4)
	res.face_formula = dump(get_field(mgr, "<FaceScaleFormula>k__BackingField"), 4)
	res.face_edit_ids, res.face_edit_ids_err = enum_fields("app.CharacterEditDefine.FaceEditID")

	-- 脸部已解算值：CharacterBuilder → FaceEditor
	local fe = nil
	if L.builder ~= nil then
		fe = get_field(L.builder, "<FaceEditor>k__BackingField") or get_field(L.builder, "FaceEditor")
	end
	if fe ~= nil then
		res.face_editor_type = tname(fe)
		res.apply_edit_values = dump(get_field(fe, "_ApplyEditValues"), 3)
		res.face_context = dump(get_field(fe, "_Context"), 3)
		res.face_scale = dump(get_field(fe, "_FaceScale"), 3)
	else
		res.face_editor_err = "not_found"
	end

	-- 面部关节真名（「脸部位置」那条就落在这里）：两个候选来源都试
	if L.builder ~= nil then
		local epc = get_field(L.builder, "<EyeProtrusionControl>k__BackingField") or get_field(L.builder, "EyeProtrusionControl")
		if epc ~= nil then
			res.epc_type = tname(epc)
			res.face_position_hash = get_field(epc, "FaceTargetFacePositionHash")
			res.face_position_joint = dump(get_field(epc, "_FacePositionBlendJoint"), 2)
		end
		local ecc = get_field(L.builder, "<EditCheekCorrection>k__BackingField") or get_field(L.builder, "EditCheekCorrection")
		if ecc ~= nil then
			res.head_joint_hash = get_field(ecc, "HeadJointHash")
			res.head_joint = dump(get_field(ecc, "_HeadJoint"), 2)
		end
		local blend = get_field(L.builder, "<FacialBlendTarget>k__BackingField")
		if blend ~= nil then
			res.blend_target_name = try_call(blend, "get_Name")
		end
		local hm = get_field(L.builder, "<HeadMesh>k__BackingField")
		if hm ~= nil then
			res.head_mesh_type = tname(hm)
			local sk = try_call(hm, "get_Skeleton")
			res.head_mesh_skeleton_type = sk and tname(sk) or nil
		end
		-- 头部骨骼名（脸部关节要靠这套骨表才解析得到）
		local head_go = L.builder and try_call(L.builder, "get_HeadMesh")
		res.head_mesh_fallback_type = head_go and tname(head_go) or nil
	end

	return res, nil
end

-- ---------------------------------------------------------------------------
-- 6. grab_pose —— 姿势：全局常量 / 每个关节的 local+world TRS / 滑块范围 / Pretender
--    合并自：pose2, pose_ranges, consts_pose, pose_calib(discovery 部分)
-- ---------------------------------------------------------------------------

local function grab_pose()
	local res = { kind = "pose" }
	local L = locate()

	-- (1) 全局常量（EditValMin/Def/Max）
	res.consts = static_numbers("app.CharacterEditDefine")

	-- (2) 关节名清单：从 body 的骨表拿（getJointByName 只认这些名字）
	local names = {}
	if L.root ~= nil then
		local okj, joints = pcall(function() return L.root:call("get_Joints") end)
		if okj and joints then
			local n = list_count(joints)
			if n then
				for i = 0, math.min(n, 400) - 1 do
					local j = list_get(joints, i)
					local nm = j and try_call(j, "get_Name")
					if nm then names[#names + 1] = nm end
				end
			end
		end
	end
	if #names == 0 and L.root ~= nil then
		-- 退路：骨树里的名字
		for _, b in ipairs(dump_bones(L.root)) do
			if b.name then names[#names + 1] = b.name end
		end
	end
	res.name_count = #names
	res.names = names

	-- (3) 逐关节 TRS（local + world）。getJointByName 是唯一验证可用的路
	res.pose = {}
	if L.root ~= nil then
		for _, name in ipairs(names) do
			local j = nil
			pcall(function() j = L.root:getJointByName(name) end)
			if j ~= nil then
				res.pose[#res.pose + 1] = {
					name = name,
					p = vec_of(try_call(j, "get_LocalPosition")),
					q = vec_of(try_call(j, "get_LocalRotation")),
					s = vec_of(try_call(j, "get_LocalScale")),
					wp = vec_of(try_call(j, "get_Position")),
				}
			end
		end
	end
	local with_trs = 0
	for _, b in ipairs(res.pose) do if b.p and b.q and b.s then with_trs = with_trs + 1 end end
	res.pose_ok = with_trs

	-- (4) 滑块真实范围：GUI 的 getBodyEditValue()/getFaceEditValue() → FusionValue
	if L.model_editor ~= nil then
		local body_dict = try_call(L.model_editor, "getBodyEditValue")
		if body_dict ~= nil then res.body_fusion = dump(body_dict, 3) end
		local face_dict = try_call(L.model_editor, "getFaceEditValue")
		if face_dict ~= nil then res.face_fusion = dump(face_dict, 3) end
	end
	-- 让游戏自己把 Min/Max 填进 FusionValue（有些版本只有调一次才有值）
	if res.body_fusion ~= nil and L.body_editor ~= nil and res.body_fusion.entries then
		for _, kv in ipairs(res.body_fusion.entries) do
			if type(kv.k) == "number" then
				pcall(function()
					L.body_editor:call("calcEditValueClamp", kv.k, 0.0, kv.v)
				end)
			end
		end
	end

	-- (5) Pretender（姿势数据）
	res.pretender_data = dump(L.pretender_data, 3)
	res.pretender_context = dump(L.pretender_ctx, 3)
	res.define_statics = static_numbers("app.CharacterEditDefine")

	return res, nil
end

-- ---------------------------------------------------------------------------
-- 7. grab_skeleton —— 骨架/网格：关节接口 / 世界矩阵 / 包围盒 / mat4 字段
--    合并自：joint_api, joint_chain, world_joints, chain215, mesh_bbox, bbox
-- ---------------------------------------------------------------------------

local function grab_skeleton()
	local res = { kind = "skeleton" }
	local L = locate()
	res.locate = {
		preview = L.preview_type, body_editor = L.body_editor_type,
		builder = tname(L.builder),
	}

	-- (1) 接口清单（via.Joint / via.render.Skeleton / via.render.Mesh / via.mat4 / via.Transform）
	res.api = {}
	for _, ty in ipairs({
		"via.Joint", "via.render.Skeleton", "via.render.Mesh",
		"via.mat4", "via.Transform", "app.CharacterBuilder",
	}) do
		local info = typedef_info(ty)
		if info then res.api[ty] = info end
	end

	-- (2) 预览模型身份（判断读的是不是捏人预览，而不是玩家角色）
	res.builder = {
		type = tname(L.builder),
		is_edit_model = L.builder and (get_field(L.builder, "<IsEditModel>k__BackingField") or get_field(L.builder, "IsEditModel")) or nil,
		build_no = L.builder and get_field(L.builder, "<BuildNo>k__BackingField") or nil,
		is_runtime_bake = L.builder and (try_call(L.builder, "get_IsRuntimeBake")) or nil,
	}
	res.edit_values = edit_values_of(L)

	-- (3) 骨链世界矩阵（判"关节缩放继不继承"，画面高度差一倍就看这个）
	res.chain = {}
	if L.root ~= nil then
		local names = {}
		local okj, joints = pcall(function() return L.root:call("get_Joints") end)
		if okj and joints then
			local n = list_count(joints)
			if n then
				for i = 0, math.min(n, 400) - 1 do
					local j = list_get(joints, i)
					local nm = j and try_call(j, "get_Name")
					if nm then names[#names + 1] = nm end
				end
			end
		end
		for _, name in ipairs(names) do
			local j = nil
			pcall(function() j = L.root:getJointByName(name) end)
			if j ~= nil then
				res.chain[#res.chain + 1] = {
					name = name,
					lp = vec_of(try_call(j, "get_LocalPosition")),
					ls = vec_of(try_call(j, "get_LocalScale")),
					wp = vec_of(try_call(j, "get_Position")),
					lq = vec_of(try_call(j, "get_LocalRotation")),
				}
			end
		end
	end

	-- (4) 网格包围盒（身高到底变没变，看这个而不是看骨）
	res.meshes = {}
	local function collect_meshes(node, depth)
		if node == nil or depth > 6 then return end
		local mesh = try_call(node, "getComponent(System.Type)", sdk.typeof("via.render.Mesh"))
		if mesh ~= nil then
			local go = try_call(node, "get_GameObject")
			local rec = {
				name = go and try_call(go, "get_Name") or try_call(node, "get_Name"),
				type = tname(mesh),
			}
			for _, method in ipairs({ "get_BoundingBox", "get_Bounds" }) do
				local bb = try_call(mesh, method)
				if bb ~= nil then rec.bbox = dump(bb, 3) break end
			end
			local sk = try_call(mesh, "get_Skeleton")
			rec.skeleton_type = sk and tname(sk) or nil
			res.meshes[#res.meshes + 1] = rec
			if #res.meshes > 64 then return end
		end
		local t = try_call(node, "get_Transform") or get_field(node, "_Transform")
		if t == nil then return end
		local child = try_call(t, "get_Child")
		if child ~= nil then collect_meshes(child, depth + 1) end
	end
	if L.root ~= nil then collect_meshes(L.root, 0) end
	res.mesh_count = #res.meshes

	return res, nil
end

-- ---------------------------------------------------------------------------
-- 8. grab_creator —— 捏人对象定位：哪个对象才是预览 / 候选清单 / 关键接口
--    合并自：creator_probe, creator_where, api_list
-- ---------------------------------------------------------------------------

local function grab_creator()
	local res = { kind = "creator" }
	local L = locate()

	res.has_gui = L.gui ~= nil
	res.ctrl_type = L.ctrl_type
	res.model_editor_type = L.model_editor_type
	res.preview_type = L.preview_type
	res.body_editor_type = L.body_editor_type

	-- 候选对象：预览模型 / 玩家角色，各自的身高值（用来判断谁才是"捏人里那个 215"）
	res.candidates = {}
	local function add_candidate(label, obj)
		if obj == nil then return end
		local rec = { label = label, type = tname(obj) }
		local be = try_call(obj, "getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
		if be ~= nil then
			local ctx = get_field(be, "_BodyEditContext")
			local vals = ctx and get_field(ctx, "_EditValues")
			if vals ~= nil then
				local h = {}
				local n = list_count(vals)
				if n then
					for i = 0, n - 1 do
						local ev = list_get(vals, i)
						if ev then
							local kh = get_field(ev, "_EditKeyHash")
							local kv = get_field(ev, "_Value")
							if type(kh) == "number" then h[#h + 1] = { hash = kh, value = kv } end
						end
					end
				end
				rec.edit_values = h
				rec.value_count = #h
			end
			local cb = get_field(be, "_CharacterBuilder")
			if cb ~= nil then
				rec.is_edit_model = get_field(cb, "<IsEditModel>k__BackingField")
				rec.build_no = get_field(cb, "<BuildNo>k__BackingField")
			end
		end
		res.candidates[#res.candidates + 1] = rec
	end
	add_candidate("preview", L.preview)
	if L.game_object ~= nil then add_candidate("body_editor_go", L.game_object) end

	-- 玩家角色做对照（捏人和玩家往往不是同一个对象，读到 160 而不是 215 就是这个坑）
	local cm = sdk.get_managed_singleton("app.CharacterManager")
	if cm ~= nil then
		local player = try_call(cm, "get_Player") or try_call(cm, "get_ManualPlayer")
		if player ~= nil then
			local go = try_call(player, "get_GameObject") or get_field(player, "_GameObject")
			add_candidate("player", go)
		end
	end

	-- 头部/表链条的真名（后续 face 探针靠它）
	res.chain_entries = {}
	if L.builder ~= nil then
		local epc = get_field(L.builder, "<EyeProtrusionControl>k__BackingField") or get_field(L.builder, "EyeProtrusionControl")
		if epc ~= nil then
			res.chain_entries[#res.chain_entries + 1] = { entry = "EyeProtrusionControl._HeadJoint", type = tname(epc), hash = get_field(epc, "FaceTargetFacePositionHash") }
		end
		local ecc = get_field(L.builder, "<EditCheekCorrection>k__BackingField") or get_field(L.builder, "EditCheekCorrection")
		if ecc ~= nil then
			res.chain_entries[#res.chain_entries + 1] = { entry = "EditCheekCorrection._HeadJoint", type = tname(ecc), hash = get_field(ecc, "HeadJointHash") }
		end
	end

	-- 接口清单（reflection 面，给下次查字段用）
	res.typedefs = {}
	for _, ty in ipairs({
		"app.GUIPreviewModelEditor", "app.GUICharaEditCtrl", "app.BodyEditor",
		"app.CharacterEditManager", "app.CharacterBuilder", "app.PartSwapper",
	}) do
		local info = typedef_info(ty)
		if info then res.typedefs[ty] = info end
	end

	return res, nil
end

-- ---------------------------------------------------------------------------
-- 9. 可选 hook：抓游戏自己下发的每关节数值（F6 开关）
--    开过之后去拖滑块，游戏每次 setupApplyEditScales 都会记一帧；
--    按「每 10 帧一个、最多 24 个」存成样本序列，F9 抓 body 时整段带上（game_applied）。
--    用途：拖到 +100 / −100 各停一下，就能拿到「这个滑块在游戏里真正下发的那组骨」，
--    和 joint_db（表）对拍 —— 表里有、下发里没有的那些，就是这一层被过滤掉的。
-- ---------------------------------------------------------------------------

local HOOK_MAX_SAMPLES = 240
local HOOK_FRAME_STRIDE = 6

-- 判「现在拖的是哪条、拖到多少」必须读 **FusionValue._Value**：
--   _EditValues 是静态副本（手拖时全程不变）—— 前两版就是栽在它上面；
--   GUI 上的滑条位置在 FusionValue 里，跟着 UI 走。
-- 读 FusionValue 字典（body / face 共用这一份实现，别各写一遍）。
--   method = "getBodyEditValue" | "getFaceEditValue"
--   **脸部位置（3546631858 = Face_General_Face__Up__1__Down）只在 face 那一份里**，
--   body 的 FusionValue 没有它 —— 所以两处都要查，查到哪个用哪个，都不在就留空。
local function read_edit_values(method)
	local L = locate()
	local me = L.model_editor
	if me == nil then return nil end
	local dict = try_call(me, method)
	if dict == nil then return nil end
	local out = {}
	for _, kv in ipairs(dict_items(dict, 128)) do
		local fv = kv.v
		if fv ~= nil then
			local h = kv.k
			if type(h) ~= "number" then h = get_field(fv, "<Hash>k__BackingField") end
			local v = get_field(fv, "_Value")
			if type(h) == "number" and type(v) == "number" then out[h] = v end
		end
	end
	if next(out) == nil then return nil end
	return out
end

local function read_fusion()      return read_edit_values("getBodyEditValue") end
local function read_face_fusion() return read_edit_values("getFaceEditValue") end

local function hook_snapshot(be)
	local snap = { at = os.date("%H:%M:%S") }

	-- 这一帧游戏真正落下去的参数：每关节 local/world TRS
	local go = be and (try_call(be, "get_GameObject") or get_field(be, "_GameObject")) or nil
	local root = go and (try_call(go, "get_Transform") or get_field(go, "_Transform")) or nil
	if root ~= nil then
		local names = {}
		local okj, joints = pcall(function() return root:call("get_Joints") end)
		if okj and joints then
			local n = list_count(joints)
			if n then
				for i = 0, math.min(n, 400) - 1 do
					local j = list_get(joints, i)
					local nm = j and try_call(j, "get_Name")
					if nm then names[#names + 1] = nm end
				end
			end
		end
		snap.bones = {}
		for _, name in ipairs(names) do
			local j = nil
			pcall(function() j = root:getJointByName(name) end)
			if j ~= nil then
				snap.bones[#snap.bones + 1] = {
					name = name,
					ls = vec_of(try_call(j, "get_LocalScale")),
					lp = vec_of(try_call(j, "get_LocalPosition")),
					-- 旋转**必须**一起记：`app.EditTable.JointEditData` 的 7 个字段里
					-- 有一半是 Rotate，漏了它就无法证明「滑条不转骨」——
					-- 而「方向不对」这条症状恰恰可能是旋转引起的。
					-- （旧的 `ws = get_Scale` 恒为 nil：REF 的 via.Joint 没有这个方法，
					--  一直是个空字段，删掉；world 值由 local 递推，不需要另存。）
					lq = vec_of(try_call(j, "get_LocalRotation")),
				}
			end
		end
	end
	snap.bone_count = snap.bones and #snap.bones or 0
	return snap
end

-- **停手才抓**：拖动中只更新 last_fusion；值稳定下来才拍一帧稳态。
-- 判据是 FusionValue._Value 的变化量（>0.5 单位算还在拖）。
-- 一条滑块拖 0 → +100 → −100 会留下 3 帧稳态；33 条 ≈ 100 帧，每帧都带
-- 「当前所有滑条的值」，事后能按值精确分组。
local function hook_try_record(be)
	if hook_log == nil or #hook_log.samples >= HOOK_MAX_SAMPLES then return end
	if hook_log.frames % HOOK_FRAME_STRIDE ~= 0 then return end
	local fus = read_fusion()
	if fus == nil then return end

	local moved, best = nil, 0
	for h, v in pairs(fus) do
		local prev = hook_log.last_fusion[h]
		if type(prev) == "number" then
			local d = math.abs(v - prev)
			if d > best then best, moved = d, h end
		end
	end
	hook_log.last_fusion = fus

	if best > 0.5 then
		hook_log.moving = true
		if moved ~= nil then hook_log.last_moved = moved end
		return
	end
	if not hook_log.moving then return end      -- 一直静止，不重复记

	hook_log.moving = false
	local snap = hook_snapshot(be)
	if snap then
		snap.fusion = fus
		snap.focus_hash = hook_log.last_moved
		snap.focus_value = hook_log.last_moved and fus[hook_log.last_moved] or nil
		hook_log.samples[#hook_log.samples + 1] = snap
	end
end

local function hook_on()
	if hook_log ~= nil then
		say("hook already on  samples=" .. #hook_log.samples, 0xffaaaaff, 3)
		return
	end
	hook_log = { frames = 0, samples = {}, last_fusion = {}, moving = false, last_moved = nil }
	hook_err = nil
	local ok, err = pcall(function()
		local td = sdk.find_type_definition("app.BodyEditor")
		local m = td and td:get_method("setupApplyEditScales")
		if m == nil then error("method_not_found") end
		sdk.hook(m,
			function(args)
				hook_log.frames = hook_log.frames + 1
				-- pre 只记住 self；真正抓骨放 post —— pre 里抓到的还是上一次 apply 的结果
				pcall(function() hook_log.pending_be = sdk.to_managed_object(args[2]) end)
				return sdk.PreHookResult.CALL_ORIGINAL
			end,
			function(retval)
				pcall(function() hook_try_record(hook_log.pending_be) end)
				return sdk.PreHookResult.CALL_ORIGINAL
			end)
	end)
	if not ok then
		hook_err = tostring(err)
		hook_log = nil
		say("HOOK FAILED: " .. hook_err, 0xffff6666, 12)
		write_state({ ok = false, tag = "hook", err = hook_err })
	else
		say("hook ON — 去拖滑块（0 → +100 → 0 → -100）", 0xff66ff66, 8)
	end
end

local function hook_off()
	if hook_log ~= nil then
		write_state({ ok = true, tag = "hook_off", frames = hook_log.frames })
	end
	hook_log = nil
	say("hook OFF", 0xffaaaaff, 3)
end

-- ---------------------------------------------------------------------------
-- 10. F5 = 单变量扫描：全部滑块归零 → 逐条 neutral / +max / −max → 与归零基线相减
--
--     为什么要先全部归零：joint_db 那 54 根是「表里所有 edit 堆在一起」的结果，
--     单推一条滑块时别的滑块还在叠加，信号被掩盖（腰高当初测不出来就是这么来的）。
--     归零之后只动一条，差值里就只剩这一条自己的效果。
--
--     产物 dd2_body_scan.json：每条滑动 plus/minus 两个方向**只列真正变了的骨**
--     （超过噪声底的），直接就是「这条滑块管哪几根骨、动多少」。
-- ---------------------------------------------------------------------------

local HASH_HEIGHT = 1497737450          -- General_Height_Height（唯一不在 ±100 空间里的滑块）
local SCAN_MAX_STEPS_GUARD = 4000

local SCAN = {
	phase = "idle", steps = nil, si = 0, wait = 0,
	acc = nil, out = nil, sliders = nil, original = nil,
	root = nil, names = nil, bones = nil,
}

local function scan_median(t)
	if #t == 0 then return 0 end
	table.sort(t)
	local n = #t
	if n % 2 == 1 then return t[math.floor((n + 1) / 2)] end
	return (t[math.floor(n / 2)] + t[math.floor(n / 2) + 1]) / 2
end

local function scan_sample(name_rec, joint)
	local p = vec_of(try_call(joint, "get_LocalPosition"))
	local s = vec_of(try_call(joint, "get_LocalScale"))
	local r = vec_of(try_call(joint, "get_LocalRotation"))
	local rec = name_rec
	rec.p = rec.p or { {}, {}, {} }
	rec.s = rec.s or { {}, {}, {} }
	rec.r = rec.r or { {}, {}, {}, {} }
	if p then rec.p[1][#rec.p[1] + 1] = p.x; rec.p[2][#rec.p[2] + 1] = p.y; rec.p[3][#rec.p[3] + 1] = p.z end
	if s then rec.s[1][#rec.s[1] + 1] = s.x; rec.s[2][#rec.s[2] + 1] = s.y; rec.s[3][#rec.s[3] + 1] = s.z end
	if r then rec.r[1][#rec.r[1] + 1] = r.x; rec.r[2][#rec.r[2] + 1] = r.y; rec.r[3][#rec.r[3] + 1] = r.z; rec.r[4][#rec.r[4] + 1] = r.w end
end

local function scan_medians(acc)
	local out = {}
	for name, rec in pairs(acc) do
		local function m3(g) return { scan_median(g[1] or {}), scan_median(g[2] or {}), scan_median(g[3] or {}) } end
		local function m4(g) return { scan_median(g[1] or {}), scan_median(g[2] or {}), scan_median(g[3] or {}), scan_median(g[4] or {}) } end
		out[name] = { p = m3(rec.p), s = m3(rec.s), r = m4(rec.r) }
	end
	return out
end

-- 三条噪声底（实测：M 侧 p95 ≈ 0.4 mm / 1.8°；缩放取 1%）
local EPS_P, EPS_S, EPS_R = 1.0e-3, 1.0e-2, 3.0e-2

local function scan_diff(base, cur)
	local out = {}
	for name, b in pairs(cur) do
		local a = base[name]
		if a then
			local dp, ds, dr = {}, {}, {}
			local moved = false
			for i = 1, 3 do
				local d = (b.p[i] or 0) - (a.p[i] or 0)
				dp[i] = math.floor(d * 1e6 + 0.5) / 1e6
				if math.abs(d) > EPS_P then moved = true end
				local e = (b.s[i] or 1) - (a.s[i] or 1)
				ds[i] = math.floor(e * 1e5 + 0.5) / 1e5
				if math.abs(e) > EPS_S then moved = true end
			end
			for i = 1, 4 do
				local d = (b.r[i] or 0) - (a.r[i] or 0)
				dr[i] = math.floor(d * 1e5 + 0.5) / 1e5
				if i > 1 and math.abs(d) > EPS_R then moved = true end   -- w 分量单独不判
			end
			if moved then out[#out + 1] = { name = name, dp = dp, ds = ds, dr = dr } end
		end
	end
	table.sort(out, function(x, y) return x.name < y.name end)
	return out
end

local function scan_set(hash, value)
	local L = locate()
	local be, ctx = L.body_editor, L.ctx
	if be ~= nil then
		pcall(function()
			be:call("setEditValue(app.BodyEditID, System.Single, System.Boolean)", hash, value + 0.0, true)
		end)
	end
	if ctx ~= nil then
		pcall(function()
			ctx:call("setEditValue(app.BodyEditID, System.Single, System.Boolean)", hash, value + 0.0, true)
		end)
	end
end

local function scan_begin()
	if SCAN.phase == "run" then
		say("SCAN 正在跑，按 F5 无效（等它到最后）", 0xffffcc66, 4)
		return
	end
	local L = locate()
	if L.body_editor == nil or L.ctx == nil then
		say("SCAN 中止：不在捏人界面 / 没找到 BodyEditor", 0xffff6666, 8)
		return
	end
	SCAN.root = L.root
	if SCAN.root == nil then
		say("SCAN 中止：没找到骨树", 0xffff6666, 8)
		return
	end

	-- 骨名清单 + 当前值快照（结束时恢复）
	SCAN.names = {}
	local okj, joints = pcall(function() return SCAN.root:call("get_Joints") end)
	if okj and joints then
		local n = list_count(joints)
		if n then
			for i = 0, math.min(n, 400) - 1 do
				local j = list_get(joints, i)
				local nm = j and try_call(j, "get_Name")
				if nm then SCAN.names[#SCAN.names + 1] = nm end
			end
		end
	end
	if #SCAN.names == 0 then
		say("SCAN 中止：骨名为空（先换一下性别刷新预览）", 0xffff6666, 8)
		return
	end

	SCAN.sliders = {}
	SCAN.original = {}
	for _, ev in ipairs(edit_values_of(L)) do
		if type(ev.hash) == "number" then
			SCAN.original[ev.hash] = ev.value
			local is_h = (ev.hash == HASH_HEIGHT)
			SCAN.sliders[#SCAN.sliders + 1] = {
				hash = ev.hash,
				neutral = is_h and 180.0 or 0.0,
				plusv = is_h and 215.0 or 100.0,
				minusv = is_h and 140.0 or -100.0,
			}
		end
	end
	if #SCAN.sliders == 0 then
		say("SCAN 中止：没有滑块（_EditValues 为空）", 0xffff6666, 8)
		return
	end

	-- 步骤队列：归零 → 基线 → 逐条 ±
	local steps = { { a = "all_neutral" }, { a = "settle", n = 60 }, { a = "snap", tag = "base", n = 10 } }
	for _, sl in ipairs(SCAN.sliders) do
		steps[#steps + 1] = { a = "set", hash = sl.hash, v = sl.plusv }
		steps[#steps + 1] = { a = "settle", n = 24 }
		steps[#steps + 1] = { a = "snap", tag = "p:" .. sl.hash, n = 10 }
		steps[#steps + 1] = { a = "set", hash = sl.hash, v = sl.neutral }
		steps[#steps + 1] = { a = "settle", n = 12 }
		steps[#steps + 1] = { a = "set", hash = sl.hash, v = sl.minusv }
		steps[#steps + 1] = { a = "settle", n = 24 }
		steps[#steps + 1] = { a = "snap", tag = "m:" .. sl.hash, n = 10 }
		steps[#steps + 1] = { a = "set", hash = sl.hash, v = sl.neutral }
		steps[#steps + 1] = { a = "settle", n = 12 }
	end
	steps[#steps + 1] = { a = "restore" }
	steps[#steps + 1] = { a = "done" }

	SCAN.steps = steps
	SCAN.si = 1
	SCAN.wait = 0
	SCAN.acc = nil
	SCAN.out = {
		kind = "scan",
		at = os.date("%Y-%m-%d %H:%M:%S"),
		bone_names = SCAN.names,
		bone_count = #SCAN.names,
		sliders = {},
		snaps = {},
		note = "先全部归零再单条 ±max，和归零基线相减；只列超过噪声底的骨",
	}
	SCAN.phase = "run"
	say("SCAN 开始：" .. #SCAN.sliders .. " 条滑块，别动键鼠", 0xff66ff66, 6)
end

local function scan_tick()
	if SCAN.phase ~= "run" then return end
	local st = SCAN.steps[SCAN.si]
	if st == nil or SCAN.si > SCAN_MAX_STEPS_GUARD then
		SCAN.phase = "idle"
		return
	end

	if st.a == "settle" then
		if SCAN.wait > 0 then
			SCAN.wait = SCAN.wait - 1
			return
		end
		SCAN.si = SCAN.si + 1
		return
	end

	if st.a == "snap" then
		if SCAN.acc == nil then
			SCAN.acc = {}
			SCAN.wait = st.n
		end
		for _, name in ipairs(SCAN.names) do
			local j = nil
			pcall(function() j = SCAN.root:getJointByName(name) end)
			if j ~= nil then
				SCAN.acc[name] = SCAN.acc[name] or {}
				scan_sample(SCAN.acc[name], j)
			end
		end
		SCAN.wait = SCAN.wait - 1
		if SCAN.wait <= 0 then
			local med = scan_medians(SCAN.acc)
			if st.tag == "base" then
				SCAN.out.snaps.base = med
			elseif SCAN.out.snaps.base ~= nil then
				local side, hs = st.tag:match("^(%a):(%d+)$")
				if side and hs then
					local h = tonumber(hs)
					SCAN.out.snaps[st.tag] = nil            -- 原始中位数不落盘，只留差值
					local diff = scan_diff(SCAN.out.snaps.base, med)
					local rec = nil
					for _, s in ipairs(SCAN.out.sliders) do
						if s.hash == h then rec = s break end
					end
					if rec == nil then
						rec = { hash = h }
						SCAN.out.sliders[#SCAN.out.sliders + 1] = rec
					end
					if side == "p" then rec.plus = diff else rec.minus = diff end
					rec.plus_count = rec.plus and #rec.plus or 0
					rec.minus_count = rec.minus and #rec.minus or 0
					rec.dead = (rec.plus_count == 0 and rec.minus_count == 0)
				end
			end
			SCAN.acc = nil
			SCAN.si = SCAN.si + 1
		end
		return
	end

	if st.a == "all_neutral" then
		for _, sl in ipairs(SCAN.sliders) do scan_set(sl.hash, sl.neutral) end
		SCAN.si = SCAN.si + 1
		return
	end

	if st.a == "set" then
		scan_set(st.hash, st.v)
		SCAN.si = SCAN.si + 1
		return
	end

	if st.a == "restore" then
		for h, v in pairs(SCAN.original or {}) do
			if type(v) == "number" then scan_set(h, v) end
		end
		SCAN.si = SCAN.si + 1
		return
	end

	if st.a == "done" then
		SCAN.phase = "idle"
		-- 补上每条滑块的定义（中性/上下限），再落盘
		for _, sl in ipairs(SCAN.sliders) do
			local rec = nil
			for _, s in ipairs(SCAN.out.sliders) do
				if s.hash == sl.hash then rec = s break end
			end
			if rec == nil then
				rec = { hash = sl.hash, plus_count = 0, minus_count = 0, dead = true }
				SCAN.out.sliders[#SCAN.out.sliders + 1] = rec
			end
			rec.neutral, rec.plus_value, rec.minus_value = sl.neutral, sl.plusv, sl.minusv
		end
		SCAN.out.scan_at = os.date("%Y-%m-%d %H:%M:%S")
		local dead = 0
		for _, s in ipairs(SCAN.out.sliders) do if s.dead then dead = dead + 1 end end
		SCAN.out.dead_count = dead
		local ok = save("dd2_body_scan.json", SCAN.out, "scan")
		say("SCAN DONE  " .. #SCAN.out.sliders .. " 条 / 空转 " .. dead, ok and 0xff66ff66 or 0xffff6666, 10)
		SCAN.out = nil
		SCAN.steps = nil
		return
	end

	SCAN.si = SCAN.si + 1
end

-- ---------------------------------------------------------------------------
-- 12. F4 = 四段扫描录制（按键触发）
--
--     用户定的顺序（这套是「基准」的定义，别改回逐条交替换端那版）：
--       ① 1 帧  全部拖到最左                 ← 基准
--       ② N 帧  按清单顺序逐条拖到最右      ← 正向累积（第 i 帧 = 前 i 条在右）
--       ③ 1 帧  确认全部最右                 ← 叠加预测的实测值
--       ④ N 帧  按清单顺序逐条拖回最左      ← 反向累积
--
--     屏幕常驻提示「第 N/总步数 步 · 名字 → 拖到最右(215)」，到位按 F4 记一帧并自动进位（女 66 步 / 男 62 步）；
--     F2 跳过这一步，F3 中止（不落盘）。跑到最后一步自动落盘 dd2_body_trace_<性别>.json。
--
--     为什么这么切（这是有依据的，不是为了整齐）：
--       ②与④对同一条滑条给出**两个不同上下文**下的增量——两者相等即「可加」，
--       不等即存在耦合，差值本身就是耦合量。而 66/62 帧落在 32/30 维里是**超定**的，
--       可以直接最小二乘拟合「滑条值 → 骨 TRS」，不必先假定可分离。
--       旧版「条1右→条1左→条2右…」只有单条自身两端、没有共同基准，
--       差出来的一直混着其它条的余量（trace_F 里其它条停在 95/86/100/77）。
--
--     为什么不用"停手自动抓"：判稳阈值和抖动都会误判；按键是唯一明确的"就是这里"。
-- ---------------------------------------------------------------------------

-- **用户在游戏 UI 里逐条核对过的清单和范围**（女 32 条 / 男 30 条，这就是权威，不要拿 FusionValue 的
-- MinRatio/MaxRatio 去推 —— 那套算出来是 ±100，但 UI 上身高是 160~215）：
--   身体 7 / 头部 7（含脸部位置）/ 上半身 12 / 下半身 6
-- 躯干长度在这版 UI 里没有单独滑块（由身高/幅度驱动），不列。
--
-- **肌肉程度（300776439）已从清单移除，证据三条**：
--   ① 不在 `_BodyEditJointDB`（两性别合起来只有 32 个 edit key，没有它）
--   ② 不在 `getBodyEditValue` 的 FusionValue 里
--   ③ 上一轮把它拖到两端，192 根骨的 lp/ls 与基准帧**逐字节相同**
-- 它改的是蒙皮权重（`_BodyWeightData.MuscleWeightData` 按 `_MuscleStyle` 记权重，
-- `_BaseMuscleWeight = 0.2`），不是骨 TRS —— 放进扫描只白占两步。
--
-- **脸部位置（3546631858）留在清单里，但它的值不在 body 的 FusionValue 里**：
-- 它是 face 侧的 `Face_General_Face__Up__1__Down`（值域 -100~100、默认 0、Ratio=-0.5 @ -50），
-- 关节表在 `_FaceEditJointDB` → 关节 hash **477866786**（= `face_position_hash`），
-- 只做 `_UpperTranslate.y = -0.004481` / `_LowerTranslate.y = +0.007484`，旋转缩放恒等。
-- rec_capture 现在会同时查 face 那份融合值，所以这一条能测到了。
local REC_LIST_F = {
	-- 身体
	{ h = 1497737450, n = "身高",           lo = 140,  hi = 215 },
	{ h = 3845860653, n = "腰高",           lo = -100, hi = 100 },
	{ h = 4206130288, n = "肩颈处肌肉量",     lo = -100, hi = 100 },
	{ h = 3572613277, n = "上半身肌肉量",     lo = -100, hi = 100 },
	{ h = 813011489,  n = "下半身肌肉量",     lo = -100, hi = 100 },
	{ h = 1757076811, n = "上半身幅度",       lo = -100, hi = 100 },
	{ h = 750713856,  n = "下半身幅度",       lo = -100, hi = 100 },
	-- 头部
	{ h = 323033925,  n = "头部整体尺寸",     lo = -100, hi = 100 },
	{ h = 1332362251, n = "头部长度",        lo = -100, hi = 100 },
	{ h = 1137593827, n = "头部宽度",        lo = -100, hi = 100 },
	{ h = 4099443574, n = "头部厚度",        lo = -100, hi = 100 },
	{ h = 3546631858, n = "脸部位置",        lo = -100, hi = 100 },
	{ h = 1458806590, n = "脖子长度",        lo = -100, hi = 100 },
	{ h = 175188792,  n = "脖子粗细",        lo = -100, hi = 100 },
	-- 上半身
	{ h = 2908557143, n = "肩宽",           lo = -100, hi = 100 },
	{ h = 2092571651, n = "肩部尺寸",        lo = -100, hi = 100 },
	{ h = 3467158119, n = "胸部厚度",        lo = -100, hi = 100 },
	{ h = 1673052757, n = "胸部尺寸",        lo = -100, hi = 100 },
	{ h = 2846328871, n = "胸部聚拢程度",     lo = 0,    hi = 100 },
	{ h = 4061319525, n = "胸部位置",        lo = -100, hi = 100 },
	{ h = 2127619803, n = "腰宽",           lo = -100, hi = 100 },
	{ h = 2640155802, n = "身体厚度",        lo = -100, hi = 100 },
	{ h = 932575279,  n = "手臂长度",        lo = -100, hi = 100 },
	{ h = 3288601300, n = "手臂粗细",        lo = -100, hi = 100 },
	{ h = 3702242246, n = "上臂粗细",        lo = -100, hi = 100 },
	{ h = 1061052512, n = "小臂粗细",        lo = -100, hi = 100 },
	-- 下半身
	{ h = 4206872559, n = "腰部宽度",        lo = -100, hi = 100 },
	{ h = 2157976120, n = "腰部厚度",        lo = -100, hi = 100 },
	{ h = 1638947135, n = "臀部尺寸",        lo = -100, hi = 100 },
	{ h = 1766348416, n = "腿部（整体）粗细", lo = -100, hi = 100 },
	{ h = 3827629560, n = "大腿粗细",        lo = -100, hi = 100 },
	{ h = 3517878099, n = "小腿粗细",        lo = -100, hi = 100 },
}

-- 当前预览是男还是女（男女是两套数据，混着拖就废了）。
-- _PrevGender 是 Nullable<app.Gender>：_Value 可能是性别哈希（2776536455=M / 1910070090=F，
-- 来自 _BodyEditJointDB 的第一层键），也可能只是枚举 0/1 —— 两种都认。
local GENDER_HASH = { [2776536455] = "M", [1910070090] = "F" }

local function current_gender()
	local L = locate()
	local be = L.body_editor
	local g = be and get_field(be, "_PrevGender") or nil
	local v = g and get_field(g, "_Value") or nil
	if type(v) == "number" then
		if GENDER_HASH[v] then return GENDER_HASH[v] end
		if v == 0 then return "M" end
		if v == 1 then return "F" end
		return "g" .. string.format("%x", v)
	end
	return "?"
end

-- 男体没有这两条（UI 上不存在），其余与女体一致
local REC_LIST_M = {
	{ h = 1497737450, n = "身高",           lo = 140,  hi = 215 },
	{ h = 3845860653, n = "腰高",           lo = -100, hi = 100 },
	{ h = 4206130288, n = "肩颈处肌肉量",     lo = -100, hi = 100 },
	{ h = 3572613277, n = "上半身肌肉量",     lo = -100, hi = 100 },
	{ h = 813011489,  n = "下半身肌肉量",     lo = -100, hi = 100 },
	{ h = 1757076811, n = "上半身幅度",       lo = -100, hi = 100 },
	{ h = 750713856,  n = "下半身幅度",       lo = -100, hi = 100 },
	{ h = 323033925,  n = "头部整体尺寸",     lo = -100, hi = 100 },
	{ h = 1332362251, n = "头部长度",        lo = -100, hi = 100 },
	{ h = 1137593827, n = "头部宽度",        lo = -100, hi = 100 },
	{ h = 4099443574, n = "头部厚度",        lo = -100, hi = 100 },
	{ h = 3546631858, n = "脸部位置",        lo = -100, hi = 100 },
	{ h = 1458806590, n = "脖子长度",        lo = -100, hi = 100 },
	{ h = 175188792,  n = "脖子粗细",        lo = -100, hi = 100 },
	{ h = 2908557143, n = "肩宽",           lo = -100, hi = 100 },
	{ h = 2092571651, n = "肩部尺寸",        lo = -100, hi = 100 },
	{ h = 3467158119, n = "胸部厚度",        lo = -100, hi = 100 },
	{ h = 1673052757, n = "胸部尺寸",        lo = -100, hi = 100 },
	{ h = 2127619803, n = "腰宽",           lo = -100, hi = 100 },
	{ h = 2640155802, n = "身体厚度",        lo = -100, hi = 100 },
	{ h = 932575279,  n = "手臂长度",        lo = -100, hi = 100 },
	{ h = 3288601300, n = "手臂粗细",        lo = -100, hi = 100 },
	{ h = 3702242246, n = "上臂粗细",        lo = -100, hi = 100 },
	{ h = 1061052512, n = "小臂粗细",        lo = -100, hi = 100 },
	{ h = 4206872559, n = "腰部宽度",        lo = -100, hi = 100 },
	{ h = 2157976120, n = "腰部厚度",        lo = -100, hi = 100 },
	{ h = 1638947135, n = "臀部尺寸",        lo = -100, hi = 100 },
	{ h = 1766348416, n = "腿部（整体）粗细", lo = -100, hi = 100 },
	{ h = 3827629560, n = "大腿粗细",        lo = -100, hi = 100 },
	{ h = 3517878099, n = "小腿粗细",        lo = -100, hi = 100 },
}

local REC = { active = false, idx = 1, out = nil, steps = nil, list = nil, gender = nil }

-- 把「清单」摊成「步骤序列」：① 全左锚点 → ② 逐条到右 → ③ 全右锚点 → ④ 逐条回左。
-- 锚点步没有 h，只记一帧融合值 + 骨树（它的 focus_hash 为 nil）。
local function rec_build_steps(list)
	local steps = { { kind = "anchor", n = "全部拖到最左", note = "把所有滑条拖到最左（各自最小值）" } }
	for i = 1, #list do
		local e = list[i]
		steps[#steps + 1] = { kind = "up", h = e.h, n = e.n, tgt = e.hi, lo = e.lo, hi = e.hi }
	end
	steps[#steps + 1] = { kind = "anchor", n = "确认全部最右", note = "确认所有滑条都在最右（这是叠加预测的实测值）" }
	for i = 1, #list do
		local e = list[i]
		steps[#steps + 1] = { kind = "down", h = e.h, n = e.n, tgt = e.lo, lo = e.lo, hi = e.hi }
	end
	return steps
end

local function rec_cur()
	if REC.steps == nil then return nil end
	return REC.steps[REC.idx]
end

-- 最后一步走完就落盘（中止走另一条路，不落盘，避免留半截产物）
local function rec_finish()
	REC.active = false
	REC.out.count = #REC.out.sliders
	REC.out.steps = #REC.steps
	say("REC 完成：" .. tostring(REC.out.count) .. " 帧已落盘", 0xff66ff66, 8)
	save("dd2_body_trace_" .. tostring(REC.gender) .. ".json", REC.out, "trace")
end

-- F2 = 跳过当前步（UI 上不存在 / 拖不动时用），不记录直接进位
local function rec_skip()
	if not REC.active then return end
	local e = rec_cur()
	REC.idx = REC.idx + 1
	say("跳过 " .. tostring(e and e.n), 0xffffaa66, 4)
	if REC.idx > #REC.steps then rec_finish() end
end

local function rec_toggle()
	if REC.active then
		REC.active = false
		local n = REC.out and REC.out.sliders and #REC.out.sliders or 0
		say("REC 中止（已记 " .. n .. " 帧，未落盘）", 0xffaaaaff, 8)
		return
	end
	REC.gender = current_gender()
	REC.list = (REC.gender == "M") and REC_LIST_M or REC_LIST_F
	REC.steps = rec_build_steps(REC.list)
	REC.idx = 1
	REC.out = {
		kind = "trace",
		gender = REC.gender,
		at = os.date("%Y-%m-%d %H:%M:%S"),
		note = "四段扫描：全最左 → 逐条最右（正向累积）→ 全最右 → 逐条最左（反向累积）；range 来自游戏 UI（用户核对）",
		sliders = {},
	}
	REC.active = true
	say("REC 开始 [" .. tostring(REC.gender) .. "]：" .. #REC.steps .. " 步，每步按一次 F4（F2 跳过 / F3 中止）", 0xff66ff66, 8)
end

local function rec_capture()
	if not REC.active then return end
	local e = rec_cur()
	if e == nil then rec_finish() return end
	local L = locate()
	local snap = hook_snapshot(L.body_editor)
	if snap == nil then
		say("REC：抓不到骨树，跳过这一帧", 0xffff6666, 6)
		return
	end
	local fus = read_fusion() or {}
	local ffus = read_face_fusion() or {}
	snap.step_kind = e.kind
	snap.focus_hash = e.h
	snap.focus_name = e.n
	-- 有的滑条不在 body 的 FusionValue 里（脸部位置只在 face 那份），两处都查；
	-- 都不在就是 nil（肌肉程度已从清单移除，它本来就不动骨骼）。
	snap.focus_value = e.h and (fus[e.h] or ffus[e.h]) or nil
	snap.target = e.tgt
	if e.lo ~= nil then snap.ui_range = { lo = e.lo, hi = e.hi } end
	snap.fusion = fus
	if next(ffus) ~= nil then snap.face_fusion = ffus end
	REC.out.sliders[#REC.out.sliders + 1] = snap
	say(string.format("已记 %d/%d  %s%s (读回 %s)", #REC.out.sliders, #REC.steps,
		tostring(e.n), e.tgt and (" → " .. tostring(e.tgt)) or "",
		tostring(e.h and (fus[e.h] or ffus[e.h]) or "n/a")), 0xff66ff66, 3)
	REC.idx = REC.idx + 1
	if REC.idx > #REC.steps then rec_finish() end
end

-- ---------------------------------------------------------------------------
-- 13. 键处理 + 状态绘制
-- ---------------------------------------------------------------------------

local JOBS = {
	body = grab_body,
	face = grab_face,
	pose = grab_pose,
	skeleton = grab_skeleton,
	creator = grab_creator,
}
local ORDER = { "body", "face", "pose", "skeleton", "creator" }

local function run_one(name)
	local fn = JOBS[name]
	if fn == nil then return false end
	say("running " .. name .. " ...", 0xffffcc66, 4)
	local ok, res, err = pcall(fn)
	if not ok then
		say(name .. " ERROR: " .. tostring(res), 0xffff6666, 12)
		write_state({ ok = false, tag = name, err = tostring(res) })
		return false
	end
	if res == nil then
		say(name .. " SKIP: " .. tostring(err), 0xffff6666, 10)
		write_state({ ok = false, tag = name, err = tostring(err) })
		return false
	end
	return save(OUT[name] or ("dd2_" .. name .. ".json"), res, name)
end

local function run_all()
	local okn = 0
	for _, name in ipairs(ORDER) do
		if run_one(name) then okn = okn + 1 end
	end
	say("ALL DONE  " .. okn .. "/" .. #ORDER, okn == #ORDER and 0xff66ff66 or 0xffffcc66, 10)
	return okn
end

local KEY = {
	F2 = 0x71, F3 = 0x72, F4 = 0x73, F5 = 0x74, F6 = 0x75, F7 = 0x76, F8 = 0x77, F9 = 0x78, F10 = 0x79, F11 = 0x7A, F12 = 0x7B,
}
local down = {}

local function pressed(vk)
	local d = false
	pcall(function() d = reframework:is_key_down(vk) == true end)
	local was = down[vk]
	down[vk] = d
	return d and not was
end

re.on_frame(function()
	-- F5 扫描是长时间状态机，跑的时候不让别的键插进来（插进来会改值、污染采样）
	if SCAN.phase == "run" then
		scan_tick()
		local st = SCAN.steps and SCAN.steps[SCAN.si]
		local total = SCAN.steps and #SCAN.steps or 0
		pcall(function()
			draw.text("SCAN " .. tostring(SCAN.si) .. "/" .. tostring(total) .. "  别动键鼠（F5 无效）", 60, 80, 0xffffcc66)
		end)
		return
	end

	if pressed(KEY.F2) then rec_skip() end
	if pressed(KEY.F3) then rec_toggle() end
	if pressed(KEY.F4) then rec_capture() end
	if pressed(KEY.F5) then scan_begin() end
	if pressed(KEY.F6) then
		if hook_log == nil then hook_on() else hook_off() end
	end
	if pressed(KEY.F7) then run_one("body") end
	if pressed(KEY.F8) then run_one("face") end
	if pressed(KEY.F9) then run_all() end
	if pressed(KEY.F10) then run_one("pose") end
	if pressed(KEY.F11) then run_one("skeleton") end
	if pressed(KEY.F12) then run_one("creator") end

	-- 录制中的常驻提示：这一步做哪条、拖到哪个端、按哪个键
	if REC.active then
		local e = rec_cur()
		if e ~= nil then
			local txt
			if e.kind == "anchor" then
				txt = string.format("[%s] REC %d/%d  %s  →  到位后按 F4  （F2 跳过 / F3 中止）",
					tostring(REC.gender or "?"), REC.idx, #REC.steps, tostring(e.note or e.n))
			else
				local dir = (e.kind == "up") and "最右" or "最左"
				txt = string.format("[%s] REC %d/%d  %s  →  拖到%s (%s) 后按 F4  （F2 跳过 / F3 中止）",
					tostring(REC.gender or "?"), REC.idx, #REC.steps, tostring(e.n), dir, tostring(e.tgt))
			end
			pcall(function() draw.text(txt, 60, 100, 0xffffff66) end)
		end
	end

	if status_text ~= nil and os.clock() < status_until then
		pcall(function() draw.text(status_text, 60, 80, status_color) end)
	elseif status_text == nil or os.clock() >= status_until then
		-- 常驻提示：按键说明（不闪烁）
		pcall(function()
			local hs = hook_log and ("on " .. #hook_log.samples .. "/" .. HOOK_MAX_SAMPLES) or "off"
			draw.text("dd2_probe  F9=all  F5=scan  F7=body F8=face F10=pose F11=skel F12=creator  F6=hook(" .. hs .. ")", 60, 60, 0xff8888aa)
		end)
	end
end)

print("[dd2_probe] loaded. F9=all, F5=scan(单变量), F7=body, F8=face, F10=pose, F11=skeleton, F12=creator, F6=hook")
