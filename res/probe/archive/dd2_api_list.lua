-- MME 探针 #20：只列接口清单（方法名/返回类型/字段名），不做任何数值试探
--
-- 目的：找到「能拿到烘焙后网格 / 顶点范围」的正确入口，避免再靠试。
-- 用法：任意状态 → Reset Scripts → F9（不依赖身高、不依赖预览）
-- 输出：reframework/data/dd2_api_list.json

local OUT = "dd2_api_list.json"
local STATE = "dd2_api_list_state.json"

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

-- 列一个类型的全部方法与字段（名字 + 类型，仅此而已）
local function api_of(type_name)
	local ok, td = pcall(function() return sdk.find_type_definition(type_name) end)
	if not ok or td == nil then return { name = type_name, missing = true } end
	local out = { name = type_name, methods = {}, fields = {} }
	local okm, ms = pcall(function() return td:get_methods() end)
	if okm and ms then
		for _, m in ipairs(ms) do
			local n, r
			pcall(function() n = m:get_name() end)
			pcall(function() r = m:get_return_type():get_full_name() end)
			if n then out.methods[#out.methods + 1] = { n = n, ret = r } end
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

local TYPES = {
	"via.render.Mesh",
	"via.render.SkinnedMesh",
	"via.render.CompositeMesh",
	"via.render.MeshResource",
	"via.render.SkinResource",
	"via.mesh.Mesh",
	"app.CharacterBuilder",
	"app.PartSwapper",
	"app.BodyEditor",
	"via.Transform",
}

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), api = {}, notes = {} }
	for _, ty in ipairs(TYPES) do
		res.api[ty] = api_of(ty)
	end

	-- 顺手记一下当前能摸到的 builder 的 _Meshes 是什么类型（只记类型，不枚举内容）
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl")
	if ctrl ~= nil then
		local edit = get_field(ctrl, "Edit")
		local be = edit and get_field(edit, "BodyEdit")
		if be ~= nil then
			local cb = get_field(be, "_CharacterBuilder")
			if cb ~= nil then
				local meshes = get_field(cb, "_Meshes")
				res.notes.meshes_type = meshes and tname(meshes) or nil
				res.notes.builder_type = tname(cb)
				local sk = get_field(cb, "_PartSwapper")
				res.notes.part_swapper_type = sk and tname(sk) or nil
			end
		end
	end

	local ok = json.dump_file(OUT, res)
	local n = 0
	for _, v in pairs(res.api) do
		if not v.missing then n = n + 1 end
	end
	write_state({ ok = ok, stage = "done", types_found = n })
	status_text = "DONE api " .. tostring(n) .. "/" .. tostring(#TYPES)
	status_color = 0xff66ff66
	print("[dd2_api_list] types=" .. tostring(n))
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
	imgui.text("MME api list")
	imgui.text(done and "done" or (armed and "running..." or "F9 = list APIs"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_api_list] " .. err)
	end
end)
