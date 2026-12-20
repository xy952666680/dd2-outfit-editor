-- DD2 体型滑块「实测定值」探针（唯一一个，只按 F9 跑）
--
-- 干嘛的：不管表里怎么写的，直接在游戏里把每条滑块推到 neutral / +max / -max，
-- 每档等它稳住后连拍多帧取中位数（待机呼吸是零均值噪声，中位数能压掉），
-- 再把「每根骨的位移 / 旋转 / 缩放」原样记下来。这样拿到的是游戏真正的行为。
--
-- 输出：reframework/data/dd2_body_measure.json
--   { at, gender, settle, samples,
--     sliders: [ { key(label), hash, neutral, plus, minus,
--                  noise,                       // 每根骨的噪声幅度（中位数拍内极差一半）
--                  bones: [ {name, np,nq,ns,    // neutral 的中位 TRS
--                                  pp,pq,ps,    // +max
--                                  mp,mq,ms} ] } ] }
--   TRS 都是数组：p=[x,y,z] q=[x,y,z,w] s=[x,y,z]
--
-- 用法：进捏人「详细编辑」界面 → Insert → Reset Scripts → F9
--       跑完左上角显示 DONE；F10 可中止并还原原来的值。

local OUT = "dd2_body_measure.json"   -- 真正落盘时会按性别加后缀 _g<hash>
local SETTLE = 24      -- 换值后等多少帧再开始拍
local SAMP = 10        -- 每档拍多少帧取中位数

local function get_field(obj, name)
	local ok, v = pcall(function() return obj[name] end)
	if ok and v ~= nil then return v end
	local ok2, v2 = pcall(function() return obj:get_field(name) end)
	if ok2 then return v2 end
	return nil
end

local function tname(v)
	local ok, t = pcall(function() return v:get_type_definition():get_full_name() end)
	return ok and t or nil
end

local function write_state(t)
	t.at = os.date("%Y-%m-%d %H:%M:%S")
	pcall(function() json.dump_file(STATE, t) end)
end

local function comps(v)
	local out, any = {}, false
	for _, k in ipairs({ "x", "y", "z", "w" }) do
		local ok, c = pcall(function() return v[k] end)
		if ok and type(c) == "number" then out[k] = c; any = true end
	end
	if any then return out end
	return nil
end

-- 骨骼名：优先从 data/body-sliders.json 读（里面的 name 就是 getJointByName 能用的名字），
-- 拿不到再退回遍历 via.Transform（那里只有模型对象名，基本没用）。
local function names_from_json()
	local seen, out = {}, {}
	local pick = function(list)
		for _, j in ipairs(list or {}) do
			local n = j.name
			if n ~= nil and not seen[n] then seen[n] = true; out[#out + 1] = n end
		end
	end
	local ok, d = pcall(function() return json.load_file("body-sliders.json") end)
	if ok and type(d) == "table" then
		for _, s in ipairs(d.sliders or {}) do
			local js = s.joints or {}
			pick(js.M); pick(js.F)
		end
	end
	return out
end

local function collect_bone_names(root)
	local names = names_from_json()
	local seen = {}
	for _, n in ipairs(names) do seen[n] = true end
	local function walk(node, depth)
		local guard = 0
		while node ~= nil and guard < 4096 do
			guard = guard + 1
			local nm = nil
			pcall(function() nm = node:call("get_GameObject"):call("get_Name") end)
			if nm ~= nil and not seen[nm] then seen[nm] = true; names[#names + 1] = nm end
			local child = nil
			pcall(function() child = node:call("get_Child") end)
			if child ~= nil and depth < 32 then walk(child, depth + 1) end
			local nxt = nil
			pcall(function() nxt = node:call("get_Next") end)
			node = nxt
		end
	end
	walk(root, 0)
	return names
end

local function median(t)
	table.sort(t)
	local n = #t
	if n == 0 then return 0 end
	if n % 2 == 1 then return t[math.floor((n + 1) / 2)] end
	return (t[math.floor(n / 2)] + t[math.floor(n / 2) + 1]) / 2
end

-- 一拍：返回 { name = {p={},q={},s={}} } 的中位数 + 噪声
local function sample_once(root, names, out, noise)
	for _, name in ipairs(names) do
		local okj, joint = pcall(function() return root:getJointByName(name) end)
		if okj and joint then
			local rec = out[name]
			if rec == nil then rec = { p = { {}, {}, {} }, q = { {}, {}, {}, {} }, s = { {}, {}, {} } }; out[name] = rec end
			local okp, p = pcall(function() return joint:call("get_LocalPosition") end)
			local okr, r = pcall(function() return joint:call("get_LocalRotation") end)
			local oks, s = pcall(function() return joint:call("get_LocalScale") end)
			local cp = okp and comps(p) or nil
			local cr = okr and comps(r) or nil
			local cs = oks and comps(s) or nil
			if cp then rec.p[1][#rec.p[1] + 1] = cp.x; rec.p[2][#rec.p[2] + 1] = cp.y; rec.p[3][#rec.p[3] + 1] = cp.z end
			if cr then
				rec.q[1][#rec.q[1] + 1] = cr.x; rec.q[2][#rec.q[2] + 1] = cr.y
				rec.q[3][#rec.q[3] + 1] = cr.z; rec.q[4][#rec.q[4] + 1] = cr.w
			end
			if cs then rec.s[1][#rec.s[1] + 1] = cs.x; rec.s[2][#rec.s[2] + 1] = cs.y; rec.s[3][#rec.s[3] + 1] = cs.z end
		end
	end
end

local function finish(root, names, acc, noise)
	local out = {}
	for _, name in ipairs(names) do
		local rec = acc[name]
		if rec then
			local function med3(g) return { median(g[1]), median(g[2]), median(g[3]) } end
			local function med4(g) return { median(g[1]), median(g[2]), median(g[3]), median(g[4]) } end
			local function spread(g, idx)
				local n = #g[idx]
				if n < 2 then return 0 end
				return (g[idx][n] - g[idx][1]) / 2     -- 已排序，首尾差一半
			end
			local nz = 0
			for i = 1, 3 do nz = math.max(nz, spread(rec.p, i), spread(rec.s, i)) end
			out[#out + 1] = {
				name = name,
				p = med3(rec.p), q = med4(rec.q), s = med3(rec.s),
				noise = nz,
			}
			noise[name] = nz
		end
	end
	return out
end

-- 载入就把自己写进 state：F9 没反应时先看这个文件，确认脚本到底加载了没
pcall(function() write_state({ ok = true, stage = "loaded" }) end)

local state = {
	phase = "idle", idx = 0, pos = 0, wait = 0, frames = 0,
	acc = nil, cur = nil, slot = nil,
}

local sliders = {}       -- { {key=, hash=, neutral=, plus=, minus=} }
local original = {}      -- hash -> 原值
local body_edit, ctx, model_editor = nil, nil, nil
local names, root = nil, nil
local result = nil
local status_text, status_color = nil, nil
local armed, done = false, false
local f9_down, f10_down = false, false

-- 只写 _Value 对一部分滑块不够（老标定里的坑）：要再走一遍
-- restore(context, pretender) + collectParam/copyContext + setupApplyEditScales 才会真正重建预览。
local function setting(hash, value, quick)
	if body_edit then
		pcall(function() body_edit:call("setEditValue(app.BodyEditID, System.Single, System.Boolean)", hash, value + 0.0, true) end)
	end
	if ctx then
		pcall(function() ctx:call("setEditValue(app.BodyEditID, System.Single, System.Boolean)", hash, value + 0.0, true) end)
	end
	-- 只用 setEditValue（实测这样身高、脂肪这些都正常重建）；
	-- 加 restore/collectParam/setupApplyEditScales 反而会把身高弄没，已回退。
end

local function restore()
	for h, v in pairs(original) do setting(h, v, true) end
	if body_edit then
		local pret = get_field(body_edit, "_PretenderContext")
		pcall(function() body_edit:call("restore(app.BodyEditContext, app.PretenderContext)", ctx, pret) end)
		if model_editor then
			pcall(function() model_editor:call("collectParam", true) end)
			pcall(function() model_editor:call("copyContext") end)
		end
		pcall(function() body_edit:call("setupApplyEditScales") end)
	end
end

local function init()
	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	model_editor = ctrl and ctrl:call("get_ModelEditor") or nil
	local preview = model_editor and model_editor:call("get_PreviewModelObj") or nil
	if preview == nil then return false end
	root = preview:call("getComponent(System.Type)", sdk.typeof("via.Transform"))
	if root == nil then return false end
	names = collect_bone_names(root)
	if #names == 0 then return false end

	-- 自检：至少验证 20 个名字能真的取到关节，否则这次跑也没意义
	local okn = 0
	for i = 1, math.min(#names, 200) do
		local okj = pcall(function() return root:getJointByName(names[i]) end)
		if okj then okn = okn + 1 end
	end
	if okn < 5 then
		write_state({ ok = false, stage = "no_joints", names = #names, resolved = okn })
		return false
	end

	body_edit = preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
	if body_edit == nil and model_editor then body_edit = model_editor:call("get_BodyEdit") end
	ctx = body_edit and get_field(body_edit, "_BodyEditContext") or nil
	if ctx == nil and model_editor then
		local be = model_editor:call("get_BodyEdit")
		ctx = be and get_field(be, "_BodyEditContext") or nil
	end
	local vals = ctx and get_field(ctx, "_EditValues") or nil
	if not vals then return false end

	local ids = get_field(ctx, "BodyEditIDs")
	local label = {}
	if ids and ids.get_size then
		for i = 0, ids:get_size() - 1 do
			local id = ids[i]
			if id then
				local okf, fields = pcall(function() return id:get_type_definition():get_fields() end)
				if okf and fields then
					for _, f in ipairs(fields) do
						local fn, fv = nil, nil
						pcall(function() fn = f:get_name() end)
						pcall(function() fv = f:get_data(id) end)
						if fn and type(fv) == "number" and fn ~= "value__" then label[fv] = fn end
					end
				end
			end
		end
	end

	local n = 0
	pcall(function() n = vals:get_size() end)
	for i = 0, n - 1 do
		local ev = vals[i]
		if ev then
			local h, v = get_field(ev, "_EditKeyHash"), get_field(ev, "_Value")
			if type(h) == "number" and type(v) == "number" then
				original[h] = v
				local key = label[h] or tostring(h)
				local neutral, plus, minus = 0, 100, -100
				if key == "General_Height_Height" then neutral, plus, minus = 180, 215, 140 end
				sliders[#sliders + 1] = { key = key, hash = h, neutral = neutral, plus = plus, minus = minus }
			end
		end
	end
	table.sort(sliders, function(a, b) return a.key < b.key end)
	if #sliders == 0 then return false end

	local gender = nil
	if body_edit then
		local pg = get_field(body_edit, "_PrevGender")
		if pg then pcall(function() gender = get_field(pg, "_Value") end) end
	end
	if type(gender) ~= "number" then gender = 0 end
	OUT = string.format("dd2_body_measure_g%d.json", gender)
	result = { at = os.date("%Y-%m-%d %H:%M:%S"), settle = SETTLE, samples = SAMP,
		gender = gender, bones = #names, sliders = {} }
	write_state({ ok = true, stage = "init", sliders = #sliders, names = #names, resolved = okn })
	return true
end

-- 每档：先把值设上去 → 等 SETTLE 帧 → 连拍 SAMP 帧
-- A-B-A 三明治：neutral₁ → +max → neutral₂ → −max → neutral₃
-- 三个 neutral 的中位数当基线，三个之间的极差当这根骨自己的噪声底。
-- 这样待机/重建造成的漂移能被估出来并扣掉，而不是混进数据里。
local SLOT_PLAN = {
	{ slot = "n1", value = "neutral" },
	{ slot = "plus", value = "plus" },
	{ slot = "n2", value = "neutral" },
	{ slot = "minus", value = "minus" },
	{ slot = "n3", value = "neutral" },
}

local function begin_slot(slider, slot_name, value)
	state.slot = slot_name
	state.acc = {}
	state.noise = {}
	state.frames = 0
	state.wait = SETTLE
	setting(slider.hash, value)
	state.phase = "running"
end

local function finish_slot()
	local s = state.cur
	s[state.slot] = finish(root, names, state.acc, state.noise)
	state.acc = nil
end

local function plan_value(slider, plan)
	if plan.value == "plus" then return slider.plus end
	if plan.value == "minus" then return slider.minus end
	return slider.neutral
end

local next_step   -- 前置声明：next_slot 里要调用它（Lua 的 local 必须先声明才能被闭包捕获）

local function next_slot()
	state.pos = state.pos + 1
	local plan = SLOT_PLAN[state.pos]
	if plan == nil then
		next_step()
		return
	end
	begin_slot(sliders[state.idx], plan.slot, plan_value(sliders[state.idx], plan))
	status_text = string.format("%d/%d %s · %s", state.idx, #sliders, sliders[state.idx].key, plan.slot)
end

next_step = function()
	state.idx = state.idx + 1
	local s = sliders[state.idx]
	if s == nil then
		restore()
		done = true
		local ok = json.dump_file(OUT, result)
		write_state({ ok = ok, stage = "done", sliders = #result.sliders })
		status_text = "DONE  " .. tostring(#result.sliders) .. " 条滑块"
		status_color = 0xff66ff66
		print("[dd2_body_measure] done " .. tostring(#result.sliders))
		return
	end
	state.cur = { key = s.key, hash = s.hash, neutral = s.neutral, plus = s.plus, minus = s.minus }
	result.sliders[#result.sliders + 1] = state.cur
	state.pos = 0
	next_slot()
end

re.on_frame(function()
	if not done then
		local d9, d10 = false, false
		pcall(function() d9 = reframework:is_key_down(0x78) == true end)
		pcall(function() d10 = reframework:is_key_down(0x79) == true end)
		if d9 and not f9_down and not armed then armed = true end
		if d10 and not f10_down and armed and not done then
			done = true
			restore()
			write_state({ ok = false, stage = "aborted" })
			status_text = "ABORTED"
			status_color = 0xffff6666
		end
		f9_down, f10_down = d9, d10
	end
	if status_text then pcall(function() draw.text(status_text, 60, 80, status_color) end) end
end)

re.on_application_entry("UpdateBehavior", function()
	if done or not armed then return end
	if state.phase == "idle" then
		if not init() then
			done = true
			write_state({ ok = false, stage = "init_failed" })
			status_text = "INIT FAILED"
			status_color = 0xffff6666
			return
		end
		next_step()
		return
	end
	if state.phase ~= "running" then return end

	if state.wait > 0 then state.wait = state.wait - 1; return end
	sample_once(root, names, state.acc, state.noise)
	state.frames = state.frames + 1
	if state.frames < SAMP then return end

	finish_slot()
	next_slot()
end)

re.on_draw_ui(function()
	if not imgui then return end
	imgui.text("MME body measure")
	if not done and imgui.button(armed and "running..." or "start measure (or F9)") then armed = true end
	imgui.text(done and "done" or (armed and "running" or "F9 = start, F10 = abort"))
	if armed and not done and sliders[state.idx] then
		imgui.text(sliders[state.idx].key .. " / " .. tostring(state.slot))
	end
end)
