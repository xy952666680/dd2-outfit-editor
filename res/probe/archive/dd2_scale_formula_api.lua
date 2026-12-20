-- MME 探针 #22：查 app.BodyScaleFormula 的方法（唯一还没看过的结构）
--
-- 已排除（均有数据依据）：JointInfo 只有 _Hash；JointEditData 只有 7 字段；
-- manager 上没有逐关节权重表；bind 缩放全 1.0；分组连乘也对不上。
-- 只剩「ScaleFormula 的方法」没看 —— 名字就叫公式，可能带 calc(joint, value) 之类的入口。
--
-- 只列方法/字段名 + 参数类型；若有 (uint,float) 这类方法，用几个关节 hash × 几个 value 调一下，
-- 把返回值原样记下来。不推算、不补值。
--
-- 用法：任意状态 → Reset Scripts → F9
-- 输出：reframework/data/dd2_scale_formula_api.json

local OUT = "dd2_scale_formula_api.json"
local STATE = "dd2_scale_formula_api_state.json"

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

-- 类型清单：方法名 + 返回类型 + 参数类型列表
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
				for _, p in ipairs(m:get_param_types() or {}) do
					ps[#ps + 1] = p:get_full_name()
				end
			end)
			if n then out.methods[#out.methods + 1] = { n = n, ret = r, ps = ps } end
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

local JOINTS = {
	{ name = "Hip",           hash = 1549972489 },
	{ name = "Spine_1",       hash = 1091167843 },
	{ name = "Neck_0",        hash = 3276980779 },
	{ name = "Head_0",        hash = 3430261757 },
}
local VALUES = { 0.0, 100.0, -100.0, 215.0 }

local armed, done = false, false
local status_text, status_color = nil, nil
local f9_down = false

local function grab()
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), api = {}, calls = {} }
	res.api["app.BodyScaleFormula"] = api_of("app.BodyScaleFormula")
	res.api["app.FaceScaleFormula"] = api_of("app.FaceScaleFormula")

	-- 取实例（manager 上的 <BodyScaleFormula>k__BackingField）
	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	local formula = mgr and get_field(mgr, "<BodyScaleFormula>k__BackingField")
	res.formula_instance = formula and tname(formula) or nil

	-- 试调形如 (uint,float)->? 或 (uint)->? 的方法
	if formula ~= nil then
		local info = res.api["app.BodyScaleFormula"]
		for _, m in ipairs(info.methods or {}) do
			local ps = m.ps or {}
			local okShape = (#ps == 2 and ps[1] == "System.UInt32" and (ps[2] == "System.Single" or ps[2] == "System.Single&"))
				or (#ps == 1 and ps[1] == "System.UInt32")
			if okShape then
				for _, j in ipairs(JOINTS) do
					local vals = (#ps == 2) and VALUES or { nil }
					for _, v in ipairs(vals) do
						local r
						if #ps == 2 then
							r = try_call(formula, m.n, j.hash, v + 0.0)
						else
							r = try_call(formula, m.n, j.hash)
						end
						if r ~= nil then
							res.calls[#res.calls + 1] = {
								method = m.n, joint = j.name, value = (#ps == 2) and v or nil,
								ret_type = tname(r) or type(r),
								ret = (type(r) == "number" or type(r) == "boolean" or type(r) == "string") and r or nil,
							}
						end
					end
				end
			end
		end
	end

	local ok = json.dump_file(OUT, res)
	write_state({ ok = ok, stage = "done",
		methods = #((res.api["app.BodyScaleFormula"] or {}).methods or {}),
		calls = #res.calls, instance = res.formula_instance })
	status_text = "DONE formula 方法 " .. tostring(#((res.api["app.BodyScaleFormula"] or {}).methods or {}))
		.. " / 调用命中 " .. tostring(#res.calls)
	status_color = 0xff66ff66
	print("[dd2_scale_formula_api] ok calls=" .. tostring(#res.calls))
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
	imgui.text("MME scale formula api")
	imgui.text(done and "done" or (armed and "running..." or "F9 = dump"))
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	done = true
	local err = grab()
	if err ~= nil then
		write_state({ ok = false, stage = err })
		status_text = "FAILED  " .. err
		status_color = 0xffff6666
		print("[dd2_scale_formula_api] " .. err)
	end
end)
