-- MME 探针 #15：找出「捏人里那个 215」到底存在哪个对象/字段
--
-- 已确认的事实（探针 #14）：
--   app.GUICharaEditCtrl 存在；get_PreviewModelObj 返回的 "PreviewModel"
--   其 BodyEditor 的 _CharacterBuilder 是 IsEditModel=false / BuildNo=-1 / 身高=160
--   → 它不是捏人预览，215 在别处
--
-- 做法：把 GUICharaEditCtrl / ModelEditor / 以及它们字段里所有
--   app.BodyEditContext、EditValue[] 之类的东西全扫一遍，
--   每个都读「身高(1497737450)」和「编辑值条数」，看谁等于 215。
--
-- 输出：reframework/data/dd2_creator_where.json
-- 用法：捏人「详细编辑」→ 身高拖到最大 → Reset Scripts → F9

local OUT = "dd2_creator_where.json"
local STATE = "dd2_creator_where_state.json"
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

-- 一个 EditValue[] 里的身高
local function height_of(vals)
	if not (vals and vals.get_size) then return nil end
	local ok, n = pcall(function() return vals:get_size() end)
	if not ok or type(n) ~= "number" then return nil end
	for i = 0, n - 1 do
		local ev; pcall(function() ev = vals[i] end)
		if ev then
			local h, v = get_field(ev, "_EditKeyHash"), get_field(ev, "_Value")
			if h == HEIGHT_HASH then return v, n end
		end
	end
	return nil, n
end

-- 描述一个可能是「编辑上下文」的对象
local function probe_obj(obj, path)
	if obj == nil then return nil end
	local tn = tname(obj)
	if tn == nil then return nil end
	local rec = { path = path, type = tn }
	-- 直接是 EditValue[]
	local h, n = height_of(obj)
	if h ~= nil then
		rec.height = h
		rec.values = n
		return rec
	end
	-- 里面有 _EditValues
	local vals = get_field(obj, "_EditValues")
	if vals ~= nil then
		local h2, n2 = height_of(vals)
		rec.height = h2
		rec.values = n2
	end
	return rec
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), hits = {}, fields = {} }

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl == nil then return "no_ctrl" end
	res.ctrl_type = tname(ctrl)

	local roots = { { ctrl, "ctrl" } }
	local me = try_call(ctrl, "get_ModelEditor")
	if me ~= nil then roots[#roots + 1] = { me, "ctrl.ModelEditor" } end
	local prev = me and try_call(me, "get_PreviewModelObj")
	if prev ~= nil then roots[#roots + 1] = { prev, "ctrl.ModelEditor.PreviewModelObj" } end

	-- 逐层扫字段（深度 3），把看起来像编辑上下文的对象都记下来
	local seen = {}
	local function scan(obj, path, depth)
		if obj == nil or depth > 3 then return end
		local tn = tname(obj)
		if tn == nil or seen[path] then return end
		seen[path] = true

		local rec = probe_obj(obj, path)
		if rec and rec.height ~= nil then res.hits[#res.hits + 1] = rec end

		local okf, fields = pcall(function() return obj:get_type_definition():get_fields() end)
		if not okf or fields == nil then return end
		local count = 0
		for _, f in ipairs(fields) do
			local fn, ft
			pcall(function() fn = f:get_name() end)
			pcall(function() ft = f:get_type():get_full_name() end)
			if fn and fn ~= "value__" then
				count = count + 1
				if count <= 80 then
					local interesting = ft and (ft:find("Edit") or ft:find("Context") or ft:find("BodyEditor") or ft:find("Model"))
					if depth == 0 or interesting then
						res.fields[#res.fields + 1] = { path = path, n = fn, t = ft }
					end
					if interesting then
						local fv
						pcall(function() fv = f:get_data(obj) end)
						if fv ~= nil and tname(fv) ~= nil then
							scan(fv, path .. "." .. fn, depth + 1)
						end
					end
				end
			end
		end
	end

	for _, r in ipairs(roots) do scan(r[1], r[2], 0) end

	-- 排序：优先 height 大的/存在的
	local best
	for _, h in ipairs(res.hits) do
		if h.height ~= nil and (best == nil or h.height > (best.height or -1e9)) then best = h end
	end
	res.best = best

	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = "done", hits = #res.hits,
		best_height = best and best.height or nil, best_path = best and best.path or nil })
	status_text = "DONE 上下文 " .. tostring(#res.hits) .. " 个，最高身高 " ..
		tostring(best and best.height or "?")
	status_color = 0xff66ff66
	print("[dd2_creator_where] hits=" .. tostring(#res.hits))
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
	imgui.text("MME creator where")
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
		print("[dd2_creator_where] " .. err)
	end
end)
