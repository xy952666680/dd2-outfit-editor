-- DD2 体型「跟随录制」探针：不自己设值，只录你手拖滑块时骨发生了什么
--
-- 为什么有这个：有些滑块（比如腰高）用 setEditValue 写内存不生效，
-- 但你自己用鼠标拖它是有效果的。那就别猜了 —— 开录 25 秒，你把那条滑块从头拖到尾，
-- 每一帧把「所有编辑值 + 发生变化的骨 TRS」记下来，事后按时间对齐就知道它到底动了什么。
--
-- 触发：REFramework 面板里的按钮（或 F9）
-- 输出：reframework/data/dd2_body_trace.json
--   { at, gender, frames,
--     samples: [ { f=帧号, v={hash:value,...}, b=[ {name,p,q,s} ... ] } ] }
--   只记发生变化的骨（稀疏），所以文件很小。
--
-- 用法：进捏人「详细编辑」→ Insert → Reset Scripts → 点按钮 → 25 秒内慢慢把目标滑块
--       从最左拖到最右再拖回来 → 跑完自动落盘。

local OUT = "dd2_body_trace.json"
local STATE = "dd2_body_trace_state.json"
local SECONDS = 25
local EPS_P = 0.0002      -- 0.2mm
local EPS_Q = 0.0004
local EPS_S = 0.0004

local function get_field(obj, name)
	local ok, v = pcall(function() return obj[name] end)
	if ok and v ~= nil then return v end
	local ok2, v2 = pcall(function() return obj:get_field(name) end)
	if ok2 then return v2 end
	return nil
end

local function write_state(t)
	t.at = os.date("%Y-%m-%d %H:%M:%S")
	pcall(function() json.dump_file(STATE, t) end)
end

pcall(function() write_state({ ok = true, stage = "loaded" }) end)

local function comps(v)
	local out, any = {}, false
	for _, k in ipairs({ "x", "y", "z", "w" }) do
		local ok, c = pcall(function() return v[k] end)
		if ok and type(c) == "number" then out[k] = c; any = true end
	end
	if any then return out end
	return nil
end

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

local body_edit, ctx, model_editor, root = nil, nil, nil, nil
local names = {}
local prev = {}          -- name -> {p,q,s}
local samples = {}
local frame, running, finished = 0, false, false
local started_at = 0
local armed = false
local f9_down = false
local values_keys = {}   -- hash 列表

local function read_values()
	local out = {}
	if not ctx then return out end
	local vals = get_field(ctx, "_EditValues")
	if not vals then return out end
	local n = 0
	pcall(function() n = vals:get_size() end)
	for i = 0, math.min(n, 200) - 1 do
		local ev = vals[i]
		if ev then
			local h = get_field(ev, "_EditKeyHash")
			local v = get_field(ev, "_Value")
			if type(h) == "number" and type(v) == "number" then out[h] = v end
		end
	end
	return out
end

local function snapshot_changed()
	local out = {}
	for _, name in ipairs(names) do
		local okj, joint = pcall(function() return root:getJointByName(name) end)
		if okj and joint then
			local okp, p = pcall(function() return joint:call("get_LocalPosition") end)
			local okr, r = pcall(function() return joint:call("get_LocalRotation") end)
			local oks, s = pcall(function() return joint:call("get_LocalScale") end)
			local cp = okp and comps(p) or nil
			local cr = okr and comps(r) or nil
			local cs = oks and comps(s) or nil
			if cp and cr and cs then
				local cur = { p = { cp.x, cp.y, cp.z }, q = { cr.x, cr.y, cr.z, cr.w }, s = { cs.x, cs.y, cs.z } }
				local old = prev[name]
				local changed = (old == nil)
				if not changed then
					changed = math.abs(cur.p[1] - old.p[1]) > EPS_P or math.abs(cur.p[2] - old.p[2]) > EPS_P
						or math.abs(cur.p[3] - old.p[3]) > EPS_P
						or math.abs(cur.q[1] - old.q[1]) > EPS_Q or math.abs(cur.q[2] - old.q[2]) > EPS_Q
						or math.abs(cur.q[3] - old.q[3]) > EPS_Q or math.abs(cur.q[4] - old.q[4]) > EPS_Q
						or math.abs(cur.s[1] - old.s[1]) > EPS_S or math.abs(cur.s[2] - old.s[2]) > EPS_S
						or math.abs(cur.s[3] - old.s[3]) > EPS_S
				end
				if changed then
					prev[name] = cur
					out[#out + 1] = { name = name,
						p = { cur.p[1], cur.p[2], cur.p[3] },
						q = { cur.q[1], cur.q[2], cur.q[3], cur.q[4] },
						s = { cur.s[1], cur.s[2], cur.s[3] } }
				end
			end
		end
	end
	return out
end

local function init()
	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	if mgr == nil then return "no_manager" end
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	model_editor = ctrl and ctrl:call("get_ModelEditor") or nil
	local preview = model_editor and model_editor:call("get_PreviewModelObj") or nil
	if preview == nil then return "no_preview" end
	root = preview:call("getComponent(System.Type)", sdk.typeof("via.Transform"))
	if root == nil then return "no_root" end
	body_edit = preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor"))
	ctx = body_edit and get_field(body_edit, "_BodyEditContext") or nil
	names = names_from_json()
	if #names == 0 then return "no_names" end
	return nil
end

local status_text, status_color = nil, nil

re.on_frame(function()
	local d9 = false
	pcall(function() d9 = reframework:is_key_down(0x78) == true end)
	if d9 and not f9_down and not running and not finished then armed = true end
	f9_down = d9
	if status_text then pcall(function() draw.text(status_text, 60, 80, status_color) end) end
end)

re.on_draw_ui(function()
	if not imgui then return end
	imgui.text("MME body trace")
	if not running and not finished and imgui.button("start trace 25s (or F9)") then armed = true end
	imgui.text(finished and "done" or (running and "recording..." or "ready"))
end)

re.on_application_entry("UpdateBehavior", function()
	if finished then return end
	if not running then
		if not armed then return end
		local err = init()
		if err ~= nil then
			finished = true
			write_state({ ok = false, stage = err })
			status_text = "FAILED " .. err
			status_color = 0xffff6666
			return
		end
		running = true
		frame = 0
		started_at = os.clock()
		samples = {}
		prev = {}
		status_text = "REC 0s / " .. SECONDS .. "s"
		status_color = 0xff66ffff
		write_state({ ok = true, stage = "recording", names = #names })
		return
	end

	frame = frame + 1
	local elapsed = os.clock() - started_at
	local v = read_values()
	local b = snapshot_changed()
	samples[#samples + 1] = { f = frame, v = v, b = b }
	status_text = string.format("REC %.0fs / %ds", elapsed, SECONDS)

	if elapsed >= SECONDS then
		running = false
		finished = true
		local res = { at = os.date("%Y-%m-%d %H:%M:%S"), frames = frame,
			seconds = SECONDS, names = #names, samples = samples }
		local ok = json.dump_file(OUT, res)
		write_state({ ok = ok, stage = "done", frames = frame, samples = #samples })
		status_text = "DONE  " .. tostring(#samples) .. " 帧"
		status_color = 0xff66ff66
		print("[dd2_body_trace] done samples=" .. tostring(#samples))
	end
end)
