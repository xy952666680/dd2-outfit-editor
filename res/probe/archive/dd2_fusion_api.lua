-- MME 探针 #27：列出与 FusionValue / 编辑值范围相关的类型的方法，找出「按 hash 取 FusionValue」的入口
--
-- 背景：#25/#26 证明 FusionValue 类型存在且有 MinValue/MaxValue/DefaultValue 字段，
--       但 ctrl 及其 Edit/ModelEditor/EditCtrl/BodyEdit 上的 _ApplyEditValues 全是 nil。
--       所以要先看有哪些方法能返回 FusionValue，再决定取哪条路。
--
-- 只列方法签名（名/返回/参数），不调、不猜。
-- 输出：reframework/data/dd2_fusion_api.json

local OUT = "dd2_fusion_api.json"
local STATE = "dd2_fusion_api_state.json"

local function write_state(extra)
	extra.at = os.date("%Y-%m-%d %H:%M:%S")
	pcall(function() json.dump_file(STATE, extra) end)
end

local TYPES = {
	"app.CharacterEditDefine",
	"app.CharacterEditDefine.FusionValue",
	"app.HumanEditController",
	"app.GUICharaEditCtrl",
	"app.BodyEditContext",
	"app.BodyEditor",
	"app.GUIPreviewModelEditor",
	"app.guicharaedit.EditEnum",
}

local function api_of(type_name)
	local ok, td = pcall(function() return sdk.find_type_definition(type_name) end)
	if not ok or td == nil then return { name = type_name, missing = true } end
	local out = { name = type_name, methods = {} }
	local okm, ms = pcall(function() return td:get_methods() end)
	if okm and ms then
		for _, m in ipairs(ms) do
			local n, r, ps = nil, nil, {}
			pcall(function() n = m:get_name() end)
			pcall(function() r = m:get_return_type():get_full_name() end)
			pcall(function()
				for _, p in ipairs(m:get_param_types() or {}) do ps[#ps + 1] = p:get_full_name() end
			end)
			if n and (n:find("Fusion", 1, true) or n:find("Value", 1, true) or n:find("Range", 1, true)
				or (r and r:find("Fusion", 1, true))) then
				out.methods[#out.methods + 1] = { n = n, ret = r, ps = ps }
			end
		end
	end
	-- 静态字段也列（可能是定义表）
	local oks, fs = pcall(function() return td:get_fields() end)
	if oks and fs then
		out.fields = {}
		for _, f in ipairs(fs) do
			local n, t, st
			pcall(function() n = f:get_name() end)
			pcall(function() t = f:get_type():get_full_name() end)
			pcall(function() st = f:is_static() end)
			if n then out.fields[#out.fields + 1] = { n = n, t = t, static = st } end
		end
	end
	return out
end

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), api = {} }
	for _, t in ipairs(TYPES) do res.api[t] = api_of(t) end
	local ok = json.dump_file(OUT, res)
	local n = 0
	for _, v in pairs(res.api) do n = n + #(v.methods or {}) end
	write_state({ ok = ok, stage = "done", methods = n })
	status_text = "DONE 方法 " .. tostring(n) .. " 条 → " .. OUT
	status_color = 0xff66ff66
	print("[dd2_fusion_api] methods=" .. tostring(n))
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
	imgui.text("MME fusion api")
	imgui.text(done and "done" or (armed and "running..." or "F9 = list methods"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
	end
end)
