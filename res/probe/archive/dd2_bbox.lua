-- MME 探针 #21：按真实方法名取「烘焙后网格的包围盒」
--
-- 依据（探针 #20 的接口清单）：
--   app.CharacterBuilder : get_IsEditModel / get_BuildNo / get_IsRuntimeBake / get_PartSwapper
--   app.PartSwapper      : get_HeadMeshSwapItem / get_BodySkinSwapItem / get_UnderwearObj …（29 个 get_）
--   via.render.Mesh      : getBoundingVolume
--   via.render.CompositeMesh : get_WorldAABB
--   · via.render.SkinnedMesh / MeshResource 不存在
--
-- 输出：reframework/data/dd2_bbox.json
-- 用法：捏人「详细编辑」→ 身高拖到最大 → 等 2 秒 → Reset Scripts → F9（身高 < 200 直接报错）

local OUT = "dd2_bbox.json"
local STATE = "dd2_bbox_state.json"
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

-- 把一个「包围盒/体积」对象的数值字段全记下来（不假设字段名）
local function numeric_fields(obj, prefix, out, depth)
	if obj == nil or depth > 2 then return end
	local tn = tname(obj)
	if tn == nil then return end
	local ok, fs = pcall(function() return obj:get_type_definition():get_fields() end)
	if not ok or fs == nil then return end
	for _, f in ipairs(fs) do
		local n, v
		pcall(function() n = f:get_name() end)
		pcall(function() v = f:get_data(obj) end)
		if n and n ~= "value__" then
			if type(v) == "number" then
				out[(prefix or "") .. n] = v
			elseif v ~= nil and tname(v) ~= nil then
				-- 形如 min/max 的子结构
				local x, y, z = get_field(v, "x"), get_field(v, "y"), get_field(v, "z")
				if type(x) == "number" then
					out[(prefix or "") .. n] = { x, y, z }
				else
					numeric_fields(v, (prefix or "") .. n .. ".", out, depth + 1)
				end
			end
		end
	end
end

-- 从一个对象上找 Mesh：字段或方法都试（名字来自接口清单）
local MESH_FIELDS = { "_Mesh", "Mesh", "_SkinnedMesh", "_BodyMesh", "_HeadMesh", "_MeshObj" }
local MESH_METHODS = { "get_Mesh", "getMesh", "get_JustMesh", "get_MeshletMesh" }

local function mesh_of(obj)
	if obj == nil then return nil, nil end
	if tname(obj) == "via.render.Mesh" then return obj, "self" end
	for _, f in ipairs(MESH_FIELDS) do
		local v = get_field(obj, f)
		if v ~= nil and tname(v) == "via.render.Mesh" then return v, "field:" .. f end
	end
	for _, m in ipairs(MESH_METHODS) do
		local v = try_call(obj, m)
		if v ~= nil and tname(v) == "via.render.Mesh" then return v, "call:" .. m end
	end
	return nil, nil
end

local GETTERS = {
	"get_HeadMeshSwapItem", "get_BodySkinSwapItem", "get_HeadSkinSwapItem",
	"get_UnderwearObj", "get_TopsBdObj", "get_PantsLgObj", "get_HairObj",
}

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), items = {} }

	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl == nil then return "no_ctrl" end
	local edit = get_field(ctrl, "Edit")
	local be = edit and get_field(edit, "BodyEdit")
	if be == nil then return "no_body_edit" end
	local h = height_of(be)
	res.height = h
	if h == nil or h < 200 then return "height_not_max" end

	local cb = get_field(be, "_CharacterBuilder")
	if cb == nil then return "no_builder" end
	res.builder = {
		type = tname(cb),
		is_edit_model = try_call(cb, "get_IsEditModel"),
		build_no = try_call(cb, "get_BuildNo"),
		is_runtime_bake = try_call(cb, "get_IsRuntimeBake"),
	}
	local ps = try_call(cb, "get_PartSwapper")
	res.part_swapper_type = ps and tname(ps) or nil
	if ps == nil then return "no_part_swapper" end

	for _, g in ipairs(GETTERS) do
		local obj = try_call(ps, g)
		if obj ~= nil then
			local rec = { getter = g, obj_type = tname(obj) }
			local mesh, how = mesh_of(obj)
			rec.mesh_from = how
			if mesh ~= nil then
				rec.mesh_type = tname(mesh)
				local vol = try_call(mesh, "getBoundingVolume")
				if vol ~= nil then
					rec.volume_type = tname(vol)
					local nums = {}
					numeric_fields(vol, "", nums, 0)
					rec.volume = nums
				end
				local aabb = try_call(mesh, "get_WorldAABB")
				if aabb ~= nil then
					rec.aabb_type = tname(aabb)
					local nums = {}
					numeric_fields(aabb, "", nums, 0)
					rec.aabb = nums
				end
			end
			res.items[#res.items + 1] = rec
		end
	end

	local ok = json.dump_file(OUT, res)
	local withvol = 0
	for _, r in ipairs(res.items) do if r.volume then withvol = withvol + 1 end end
	write_state({ ok = ok, stage = "done", height = h, items = #res.items, with_volume = withvol })
	status_text = "DONE 身高=" .. tostring(h) .. " 对象 " .. tostring(#res.items) .. " 有包围盒 " .. tostring(withvol)
	status_color = 0xff66ff66
	print("[dd2_bbox] items=" .. tostring(#res.items) .. " with_volume=" .. tostring(withvol))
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
	imgui.text("MME bbox")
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
		print("[dd2_bbox] " .. err)
	end
end)
