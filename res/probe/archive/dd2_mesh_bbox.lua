-- MME 探针 #19：读「网格包围盒」+ via.mat4 真实字段名
--
-- 事实（探针 #18）：身高=215 时预览骨架所有关节 local scale 都是 1.0、位置是 rest
-- → 身高不是靠骨骼缩放，而是烘焙进网格顶点。所以要判断"游戏到底变多高"，得读网格包围盒。
-- 另外 via.mat4 的字段名猜错了（world_scale 全是 nil），这次把真实字段名列出来。
--
-- 输出：reframework/data/dd2_mesh_bbox.json
-- 用法：捏人「详细编辑」→ 身高拖到最大 → 等 2 秒 → Reset Scripts → F9

local OUT = "dd2_mesh_bbox.json"
local STATE = "dd2_mesh_bbox_state.json"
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

local function height_of(be)
	local ctx = be and get_field(be, "_BodyEditContext")
	local vals = ctx and get_field(ctx, "_EditValues")
	if not (vals and vals.get_size) then return nil end
	for i = 0, vals:get_size() - 1 do
		local ev; pcall(function() ev = vals[i] end)
		if ev and get_field(ev, "_EditKeyHash") == HEIGHT_HASH then return get_field(ev, "_Value") end
	end
	return nil
end

-- 把 via.mat4 的字段名和值都列出来（哪个名字有数就用哪个）
local function dump_matrix(m)
	if m == nil then return nil end
	local out = {}
	local ok, fs = pcall(function() return m:get_type_definition():get_fields() end)
	if ok and fs then
		for _, f in ipairs(fs) do
			local n, v
			pcall(function() n = f:get_name() end)
			pcall(function() v = f:get_data(m) end)
			if n and type(v) == "number" then out[n] = v end
		end
	end
	return out
end

local function api_of(type_name, filter)
	local ok, td = pcall(function() return sdk.find_type_definition(type_name) end)
	if not ok or td == nil then return nil end
	local out = { name = type_name, methods = {}, fields = {} }
	local okm, ms = pcall(function() return td:get_methods() end)
	if okm and ms then
		for _, m in ipairs(ms) do
			local n; pcall(function() n = m:get_name() end)
			if n and (filter == nil or n:lower():find(filter)) then
				local r; pcall(function() r = m:get_return_type():get_full_name() end)
				out.methods[#out.methods + 1] = { n = n, ret = r }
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
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), meshes = {}, api = {} }

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl == nil then return "no_ctrl" end
	local edit = get_field(ctrl, "Edit")
	local be = edit and get_field(edit, "BodyEdit")
	if be == nil then return "no_body_edit" end
	local h = height_of(be)
	res.height = h
	if h == nil or h < 200 then return "height_not_max" end

	res.api["via.render.Mesh"] = api_of("via.render.Mesh", nil)
	res.api["via.render.SkinnedMesh"] = api_of("via.render.SkinnedMesh", "bound")
	res.api["via.mat4"] = api_of("via.mat4", nil)

	local cb = get_field(be, "_CharacterBuilder")
	if cb == nil then return "no_builder" end
	local meshes = get_field(cb, "_Meshes")
	local list = {}
	if meshes then
		local ok, iter = pcall(function() return meshes:call("System.Collections.IEnumerable.GetEnumerator()") end)
		if ok and iter then
			local n = 0
			while n < 40 do
				local okm, more = pcall(function() return iter:MoveNext() end)
				if not okm or more == false then break end
				local cur; pcall(function() cur = iter._current end)
				if cur == nil then break end
				local v; pcall(function() v = cur.value end)
				if v then list[#list + 1] = v end
				n = n + 1
			end
		end
	end
	res.mesh_count = #list

	for i, mesh in ipairs(list) do
		local rec = { i = i - 1, type = tname(mesh) }
		-- 各种包围盒/顶点范围入口都试一遍
		for _, m in ipairs({ "get_BoundingBox", "get_Bounds", "get_WorldBoundingBox",
			"get_MeshResource", "getResource", "get_VertexCount", "get_WorldMatrix" }) do
			local v = try_call(mesh, m)
			if v ~= nil then
				rec[m] = tname(v) or type(v)
				if m:find("Bounding") or m:find("Bounds") then
					local bb = {}
					for _, k in ipairs({ "min", "max", "Min", "Max", "center", "size" }) do
						local f = get_field(v, k)
						if f ~= nil then
							local x, y, z = get_field(f, "x"), get_field(f, "y"), get_field(f, "z")
							if type(x) == "number" then bb[k] = { x, y, z } end
						end
					end
					if next(bb) then rec.bbox = bb end
				end
				if m == "get_WorldMatrix" then
					local raw = dump_matrix(v)
					if raw then
						rec.world_matrix_fields = raw
						local sx = math.sqrt((raw.m00 or raw.m0 or 1)^2 + (raw.m01 or raw.m4 or 0)^2)
						rec.world_scale_x_guess = sx
					end
				end
			end
		end
		res.meshes[#res.meshes + 1] = rec
	end

	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = "done", height = h, meshes = res.mesh_count,
		with_bbox = (function() local n = 0; for _, m in ipairs(res.meshes) do if m.bbox then n = n + 1 end end; return n end)() })
	status_text = "DONE 身高=" .. tostring(h) .. " 网格 " .. tostring(res.mesh_count)
	status_color = 0xff66ff66
	print("[dd2_mesh_bbox] height=" .. tostring(h) .. " meshes=" .. tostring(res.mesh_count))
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
	imgui.text("MME mesh bbox")
	imgui.text(done and "done" or (armed and "running..." or "F9 = dump (height >= 200)"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_mesh_bbox] " .. err)
	end
end)
