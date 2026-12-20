-- MME 探针 #17：找出捏人界面上「身高显示值」——FusionValue 的那条
--
-- 已确认（探针 #15）：ctrl 下所有 app.BodyEditContext 的身高编辑值都是 160（35 条）
-- 而界面上显示 215 → 215 应该在 FusionValue（有 Name/DisplayName/Hash/_Value/_Ratio/Min/Max）
--
-- 输出：reframework/data/dd2_fusion_values.json
-- 用法：捏人「详细编辑」→ 身高拖到最大 → Reset Scripts → F9

local OUT = "dd2_fusion_values.json"
local STATE = "dd2_fusion_values_state.json"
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

local function fnum(obj, name)
	local v = get_field(obj, name)
	if type(v) == "number" then return v end
	return nil
end

local function fusion_rec(fv)
	local tn = tname(fv)
	if tn == nil or not tn:find("FusionValue") then return nil end
	return {
		hash = fnum(fv, "<Hash>k__BackingField"),
		name = get_field(fv, "<Name>k__BackingField"),
		display = get_field(fv, "<DisplayName>k__BackingField"),
		value = fnum(fv, "_Value"),
		ratio = fnum(fv, "_Ratio"),
		raw = fnum(fv, "<RawValue>k__BackingField"),
		min = fnum(fv, "<MinValue>k__BackingField"),
		max = fnum(fv, "<MaxValue>k__BackingField"),
		def = fnum(fv, "<DefaultValue>k__BackingField"),
		parent_value = fnum(fv, "<ParentValue>k__BackingField"),
		parent_ratio = fnum(fv, "<ParentRatio>k__BackingField"),
	}
end

-- 沿着 Children 递归（FusionValue 有 <Children> 数组）
local function walk_fusion(fv, out, depth, seen)
	if fv == nil or depth > 6 or seen > 4000 then return end
	local rec = fusion_rec(fv)
	if rec then out[#out + 1] = rec end
	local kids = get_field(fv, "<Children>k__BackingField")
	if kids and kids.get_size then
		local ok, n = pcall(function() return kids:get_size() end)
		if ok and type(n) == "number" then
			for i = 0, math.min(n, 40) - 1 do
				local k; pcall(function() k = kids[i] end)
				walk_fusion(k, out, depth + 1, seen + 1)
			end
		end
	end
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), fusion = {}, found = {} }

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl == nil then return "no_ctrl" end
	res.ctrl_type = tname(ctrl)

	local roots = { { ctrl, "ctrl" } }
	local edit = get_field(ctrl, "Edit")
	if edit ~= nil then
		roots[#roots + 1] = { edit, "ctrl.Edit" }
		local ec = get_field(edit, "EditCtrl")
		if ec ~= nil then roots[#roots + 1] = { ec, "ctrl.Edit.EditCtrl" } end
	end

	-- 扫每个根下的字段（深度 4），凡是 FusionValue / FusionValue[] 都摊开
	local visited = 0
	local function scan(obj, path, depth)
		if obj == nil or depth > 4 or visited > 4000 then return end
		visited = visited + 1
		local tn = tname(obj)
		if tn == nil then return end
		if tn:find("FusionValue") then
			walk_fusion(obj, res.fusion, 0, 0)
			return
		end
		-- FusionValue[] 这种
		if obj.get_size then
			local ok, n = pcall(function() return obj:get_size() end)
			if ok and type(n) == "number" and n > 0 and n < 400 then
				local first; pcall(function() first = obj[0] end)
				local ftn = first and tname(first) or nil
				if ftn and ftn:find("FusionValue") then
					for i = 0, n - 1 do
						local it; pcall(function() it = obj[i] end)
						walk_fusion(it, res.fusion, 0, 0)
					end
					return
				end
			end
		end
		local okf, fields = pcall(function() return obj:get_type_definition():get_fields() end)
		if not okf or fields == nil then return end
		for _, f in ipairs(fields) do
			local fn, ft
			pcall(function() fn = f:get_name() end)
			pcall(function() ft = f:get_type():get_full_name() end)
			if fn and fn ~= "value__" and ft and (ft:find("FusionValue") or ft:find("Edit") or ft:find("Body")) then
				local fv
				pcall(function() fv = f:get_data(obj) end)
				if fv ~= nil then scan(fv, path .. "." .. fn, depth + 1) end
			end
		end
	end

	for _, r in ipairs(roots) do scan(r[1], r[2], 0) end

	-- 找出身高那条
	for _, rec in ipairs(res.fusion) do
		if rec.hash == HEIGHT_HASH then res.found[#res.found + 1] = rec end
	end

	-- 同时记 _EditValues 里的身高做对比
	local ctx = get_field(ctrl, "Edit") and get_field(get_field(ctrl, "Edit"), "BodyEdit")
	ctx = ctx and get_field(ctx, "_BodyEditContext")
	local vals = ctx and get_field(ctx, "_EditValues")
	res.edit_value_height = nil
	if vals and vals.get_size then
		for i = 0, vals:get_size() - 1 do
			local ev; pcall(function() ev = vals[i] end)
			if ev and get_field(ev, "_EditKeyHash") == HEIGHT_HASH then
				res.edit_value_height = get_field(ev, "_Value")
			end
		end
	end

	local ok = json.dump_file(OUT, res)
	local hit = res.found[1]
	write_state({ ok = ok, stage = "done", fusion_total = #res.fusion, hits = #res.found,
		height_fusion = hit and hit.value or nil, edit_height = res.edit_value_height })
	status_text = "DONE fusion " .. tostring(#res.fusion) .. " 条 / 身高 FusionValue=" ..
		tostring(hit and hit.value or "?") .. " EditValue=" .. tostring(res.edit_value_height)
	status_color = 0xff66ff66
	print("[dd2_fusion_values] fusion=" .. tostring(#res.fusion) .. " hits=" .. tostring(#res.found))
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
	imgui.text("MME fusion values")
	imgui.text(done and "done" or (armed and "running..." or "F9 = scan"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_fusion_values] " .. err)
	end
end)
