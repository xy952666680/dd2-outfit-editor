-- MME 探针 #32：验证 11 条「当前比率为 0」滑块的真实值域跨度
--
-- 已知：
--   全局常量 EditValMin=-100 / EditValDef=0 / EditValMax=100（app.CharacterEditDefine 静态字段）
--   35 条体型 + 55 条脸部 MinRatio/MaxRatio = -1/+1
--   23 条非零值滑块 value/ratio = 100
-- 未验：11 条当前比率为 0 的滑块（含 Core_Torso_Bust__Distance 胸部聚拢）
--
-- 做法：对每条待验滑块 set 值 50 → 读回 FusionValue 的 _Ratio
--       ratio ≈ 0.5 → 跨度 100；ratio ≈ 0.05 → 跨度 1000 …（跨度 = 50 / ratio）
--       测完把原值还原。
--
-- 用法：捏人界面 → Reset Scripts → F9
-- 输出：reframework/data/dd2_range_probe.json

local OUT = "dd2_range_probe.json"
local STATE = "dd2_range_probe_state.json"

local TARGETS = {
	"Core_Torso_Chest__Depth",
	"Core_Torso_Waist__Depth",
	"Core_Torso_Bust__Distance",
	"Core_Torso_Bust__Vertical",
	"Core_Pelvis_Buttock__Size",
	"Core_Neck__0__Head_Head__Length",
	"Core_Neck__0__Head_Head__Width",
	"Core_Neck__0__Head_Traps__Size",
	"Arms__0__Legs_Legs_Thickness",
	"Arms__0__Legs_Legs_Thickness_Upper",
	"Arms__0__Legs_Legs_Thickness_Lower",
}
local PROBE_VALUE = 50.0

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
	local ok, v = pcall(function() obj:call(name, unpack(args, 1, n)) end)
	if ok then return v end
	return nil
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

local function vec_of(obj)
	if obj == nil then return nil end
	local x, y, z, w
	pcall(function() x = obj.x; y = obj.y; z = obj.z; w = obj.w end)
	if type(x) ~= "number" then return nil end
	if type(w) == "number" then return { x, y, z, w } end
	return { x, y, z }
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), items = {} }

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl == nil then return "no_ctrl" end
	local me = get_field(ctrl, "<ModelEditor>k__BackingField") or get_field(ctrl, "ModelEditor")
	if me == nil then return "no_model_editor" end

	-- preview：多候选（#32 曾在 get_PreviewModelObj 上返回 nil）
	local preview, preview_from
	local cands = {
		{ label = "me.get_PreviewModelObj", v = try_call(me, "get_PreviewModelObj") },
		{ label = "me.<PreviewModelObj>", v = get_field(me, "<PreviewModelObj>k__BackingField") },
		{ label = "me.PreviewModelObj", v = get_field(me, "PreviewModelObj") },
		{ label = "me.get_Model", v = try_call(me, "get_Model") },
	}
	for _, c in ipairs(cands) do
		if c.v ~= nil and preview == nil then preview, preview_from = c.v, c.label end
	end
	res.preview_from = preview_from
	res.preview_type = preview and tname(preview) or nil

	-- BodyEditor / BodyEditContext：多候选
	local be, ctx
	if preview ~= nil then
		be = try_call(preview, "getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
	end
	res.be_from = be and "preview" or nil
	local edit = get_field(ctrl, "Edit")
	if be == nil and edit ~= nil then
		be = get_field(edit, "BodyEdit")
		if be ~= nil then res.be_from = "ctrl.Edit.BodyEdit" end
	end
	if be == nil then
		be = get_field(ctrl, "<BodyEdit>k__BackingField")
		if be ~= nil then res.be_from = "ctrl.<BodyEdit>" end
	end
	ctx = be and get_field(be, "_BodyEditContext")
	if ctx ~= nil then res.ctx_from = res.be_from end
	if ctx == nil and edit ~= nil then
		ctx = get_field(edit, "_BodyEditContext")
		if ctx ~= nil then res.ctx_from = "ctrl.Edit" end
	end
	if ctx == nil then ctx = get_field(ctrl, "_BodyEditContext") end
	if ctx ~= nil and res.ctx_from == nil then res.ctx_from = "ctrl" end
	if ctx == nil then return "no_edit_context" end

	-- 姿势：getJointByName（归档探针验证过的路径）
	res.api = { ["via.Joint"] = api_of("via.Joint") }
	res.pose = {}
	local names, seen = {}, {}
	local defs = json.load_file("body-sliders.json")
	if defs and defs.sliders then
		for _, s in ipairs(defs.sliders) do
			for _, g in ipairs({ "M", "F" }) do
				for _, j in ipairs(s.joints and s.joints[g] or {}) do
					if j.name and not seen[j.name] then seen[j.name] = true; names[#names + 1] = j.name end
				end
			end
		end
	end
	res.pose_names = #names
	local root = be and (function()
		local go = try_call(be, "get_GameObject") or get_field(be, "_GameObject")
		return go and (try_call(go, "get_Transform") or get_field(go, "_Transform"))
	end)()
	res.pose_root = root and tname(root) or nil
	if root ~= nil then
		for _, nm in ipairs(names) do
			local joint
			pcall(function() joint = root:getJointByName(nm) end)
			if joint ~= nil then
				res.pose[#res.pose + 1] = {
					name = nm,
					p = vec_of(try_call(joint, "get_LocalPosition")),
					q = vec_of(try_call(joint, "get_LocalRotation")),
					s = vec_of(try_call(joint, "get_LocalScale")),
				}
			end
		end
	end
	res.pose_hits = #res.pose
	local trs = 0
	for _, b in ipairs(res.pose) do if b.p and b.q and b.s then trs = trs + 1 end end
	res.pose_trs = trs

	local dict = try_call(me, "getBodyEditValue")
	if dict == nil then return "no_body_edit_value" end

	-- name → hash 映射（从 dict 里读）
	local by_name = {}
	local ok, iter = pcall(function() return dict:call("System.Collections.IEnumerable.GetEnumerator()") end)
	if not ok or iter == nil then return "no_enumerator" end
	for _ = 1, 200 do
		local okm, more = pcall(function() return iter:MoveNext() end)
		if not okm or more == false then break end
		local cur; pcall(function() cur = iter._current end)
		if cur == nil then break end
		local k = cur.key
		local fv = cur.value
		local nm = get_field(fv, "<Name>k__BackingField")
		if nm and k then by_name[nm] = { hash = k, fv = fv } end
	end

	for _, want in ipairs(TARGETS) do
		local rec = by_name[want]
		if rec == nil then
			res.items[#res.items + 1] = { name = want, err = "not_in_dict" }
		else
			local fv = rec.fv
			local before = { value = get_field(fv, "_Value"), ratio = get_field(fv, "_Ratio") }
			-- 设值：优先走 context.setEditValue
			try_call(ctx, "setEditValue", rec.hash, PROBE_VALUE + 0.0)
			local after_c = { value = get_field(fv, "_Value"), ratio = get_field(fv, "_Ratio") }
			if (after_c.ratio == nil) or (math.abs((after_c.ratio or 0) - (before.ratio or 0)) < 1e-9) then
				-- 换 FusionValue.set_Value
				try_call(fv, "set_Value", PROBE_VALUE + 0.0)
				after_c = { value = get_field(fv, "_Value"), ratio = get_field(fv, "_Ratio") }
			end
			local span = nil
			if after_c.ratio and math.abs(after_c.ratio) > 1e-9 then
				span = PROBE_VALUE / after_c.ratio
			end
			res.items[#res.items + 1] = {
				name = want, hash = rec.hash,
				before = before, after = after_c,
				span = span,
			}
			-- 还原
			if before.value then try_call(ctx, "setEditValue", rec.hash, before.value + 0.0) end
		end
	end

	local ok_spans = 0
	for _, it in ipairs(res.items) do if it.span and math.abs(math.abs(it.span) - 100) < 1 then ok_spans = ok_spans + 1 end end
	local got = 0
	for _, it in ipairs(res.items) do if it.span then got = got + 1 end end

	local ok2 = json.dump_file(OUT, res)
	write_state({ ok = ok2, stage = "done", targets = #TARGETS, spans = got, span_100 = ok_spans,
		pose_names = res.pose_names, pose_hits = res.pose_hits, pose_trs = res.pose_trs })
	status_text = "DONE 跨度 " .. tostring(got) .. "（=100 的 " .. tostring(ok_spans) .. "）/ 姿势 "
		.. tostring(res.pose_hits or 0) .. " 根（带TRS " .. tostring(res.pose_trs or 0) .. "）"
	status_color = 0xff66ff66
	print("[dd2_range_probe] spans=" .. tostring(got) .. " span100=" .. tostring(ok_spans))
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
	imgui.text("MME range probe")
	imgui.text(done and "done" or (armed and "running..." or "F9 = probe 50"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_range_probe] " .. err)
	end
end)
