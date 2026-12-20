-- DD2 姿势（Pretender）标定探针（手动触发）
--   F7  开始；F10 中止并恢复原值
--   只写内存里的 BodyEditor._PretenderData/_PretenderContext，不写存档 / 不改 pak
--   输出 dd2_pose_calib_<tag>.json + dd2_pose_calib_state.json
--   前置：reframework/data/body-sliders.json（用来拿可靠的关节名清单）
--   用法：游戏内进 Modify Appearance → Detailed Customization → Reset Scripts → F7；跑完屏幕弹“测试结束”
--
-- 流程：
--   1) discovery：dump Pretender 类型/字段/当前值、BodyEditor & ModelEditor 方法名、性别线索
--   2) gate：拿一个字段（默认 _SpineBend）在 +0.5，对 4 条 apply 路径各做一对
--      “零值控制 → 探针”，第一条真正改骨的路径胜出
--   3) sweep：winner 路径上，每个字段 ±0.5 各做一对“控制 → 探针”
--
-- 关键：每次 apply 后预览会整体重算（实测几十帧才稳），所以每个快照都要先等“连续两次快照
-- 完全一致”再采，且控制快照紧邻在探针之前重取。否则重算过渡会被当成姿势效果（v1 就栽在这）。
-- 判不稳（idle 一直在动）直接按 unstable_snapshot 失败，不产出假数据。
--
-- dq 约定：probeQ = baseQ * dq（dq = inv(baseQ) * probeQ），pose.js 直接用 baseQ * dq

local OUT_PREFIX = "dd2_pose_calib_"
local STATE = "dd2_pose_calib_state.json"
local SLIDERS = "body-sliders.json"

local VK_START = 0x76        -- F7
local VK_ABORT = 0x79        -- F10

local DELTA = 0.5            -- gate 用的探针值
local SWEEP = { 1.0, 0.5, -0.5, -1.0 }   -- 姿势字段范围实测 [-1,1]，两头都采才能做分段插值
local WAIT_FRAMES = 5        -- apply 后先跳过几帧再开始判稳
local SETTLE_WAIT = 4        -- 判稳时两次快照之间隔几帧
local SETTLE_MAX = 60        -- 最多判稳轮次（每轮 SETTLE_WAIT 帧，约 4 秒）
local SETTLE_DEG = 0.25      -- 相邻两帧残差低于此值就算“稳定”（apply 后是渐近收敛，永远到不了位级相同）
local SETTLE_DP = 1e-3
local EPS_P, EPS_S = 1e-5, 1e-5
local EPS_DEG = 0.02
local MAX_JOINTS = 1200

-- 运行时对象：在 init() 里赋值，必须在任何用到它们的函数之前声明，
-- 否则函数体会把它们当全局变量（REF 里静默 nil，不报错）
local body_editor, model_editor, root
local ctx, pretender_data, pretender_ctx
local preview_obj

-- ── 基础工具 ──────────────────────────────────────────────────────────────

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

local function set_field(obj, name, value)
	local ok = pcall(function() obj:set_field(name, value) end)
	if ok then return true end
	local ok2 = pcall(function() obj[name] = value end)
	return ok2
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

local function method_names(obj, filter)
	local out, seen = {}, {}
	local ok, methods = pcall(function() return obj:get_type_definition():get_methods() end)
	if not ok or not methods then return out end
	for _, m in ipairs(methods) do
		local okn, n = pcall(function() return m:get_name() end)
		if okn and type(n) == "string" then
			local keep = filter == nil or n:lower():find(filter) ~= nil
			if keep and not seen[n] then seen[n] = true; out[#out + 1] = n end
		end
	end
	table.sort(out)
	if #out > 220 then
		local cut = {}
		for i = 1, 220 do cut[i] = out[i] end
		return cut
	end
	return out
end

local function field_dump(obj, depth)
	local out = { __type = tname(obj) }
	local okf, fields = pcall(function() return obj:get_type_definition():get_fields() end)
	if not okf or not fields then return out end
	local n = 0
	for _, f in ipairs(fields) do
		n = n + 1
		if n > 200 then out._truncated = true; break end
		local name = "?"; pcall(function() name = f:get_name() end)
		local okv, val = pcall(function() return f:get_data(obj) end)
		if okv and val ~= nil then
			local tv = type(val)
			if tv == "number" or tv == "boolean" or tv == "string" then
				out[name] = val
			else
				local c = comps(val)
				if c then
					out[name] = c
				else
					-- 一层引用（如 Pretender 里的子结构 / EditValue 包装）
					local inner = (depth or 0) > 0 and get_field(val, "_Value") or nil
					if type(inner) == "number" then
						out[name] = { __type = tname(val), _Value = inner }
					else
						out[name] = { __type = tname(val) or tostring(val) }
					end
				end
			end
		end
	end
	return out
end

-- ── 四元数（x,y,z,w） ─────────────────────────────────────────────────────

local function qnorm(q)
	local n = math.sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w)
	if n < 1e-12 then return { x = 0, y = 0, z = 0, w = 1 } end
	return { x = q.x / n, y = q.y / n, z = q.z / n, w = q.w / n }
end

local function qmul(a, b)
	return {
		x = a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
		y = a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
		z = a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
		w = a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z,
	}
end

local function qinv(a)
	local n = a.x * a.x + a.y * a.y + a.z * a.z + a.w * a.w
	if n < 1e-12 then return { x = 0, y = 0, z = 0, w = 1 } end
	return { x = -a.x / n, y = -a.y / n, z = -a.z / n, w = a.w / n }
end

local function qangle_deg(q)
	local w = math.abs(q.w)
	if w > 1 then w = 1 end
	return 2 * math.acos(w) * 180 / math.pi
end

-- probeQ = baseQ * dq；符号统一 w >= 0
local function qdelta(baseQ, probeQ)
	local dq = qmul(qinv(qnorm(baseQ)), qnorm(probeQ))
	if dq.w < 0 then dq.x, dq.y, dq.z, dq.w = -dq.x, -dq.y, -dq.z, -dq.w end
	return dq
end

local function r6(v)
	if type(v) ~= "number" then return v end
	return tonumber(string.format("%.6f", v))
end

-- 一组差异里的最大残差：角度（度）与位移
local function residuals(changed)
	local max_ang, max_dp, max_ds = 0, 0, 0
	for _, c in ipairs(changed) do
		if (c.ang or 0) > max_ang then max_ang = c.ang end
		if c.dp then
			local m = math.max(math.abs(c.dp[1]), math.abs(c.dp[2]), math.abs(c.dp[3]))
			if m > max_dp then max_dp = m end
		end
		if c.ds then
			local m = math.max(math.abs(c.ds[1] - 1), math.abs(c.ds[2] - 1), math.abs(c.ds[3] - 1))
			if m > max_ds then max_ds = m end
		end
	end
	return max_ang, max_dp, max_ds
end

-- ── 关节 ──────────────────────────────────────────────────────────────────

local joint_names = {}
local joint_names_src = "none"

local function load_slider_joint_names()
	local defs = json.load_file(SLIDERS)
	local set = {}
	if defs and defs.sliders then
		for _, s in ipairs(defs.sliders) do
			for _, g in ipairs({ "M", "F" }) do
				for _, j in ipairs(s.joints and s.joints[g] or {}) do
					if j.name and not set[j.name] then set[j.name] = true end
				end
			end
		end
	end
	local keys = {}
	for k in pairs(set) do keys[#keys + 1] = k end
	table.sort(keys)
	return keys
end

-- 尝试按索引枚举全部关节（getJointCount / getJointByIndex 一类的 getter）
local function enum_by_index(root, probe_joint)
	local count_fn, index_fn = nil, nil
	for _, cand in ipairs({ "getJointCount", "get_JointCount", "getJointNum", "get_JointNum" }) do
		local ok, v = pcall(function() return probe_joint:call(cand) end)
		if ok and type(v) == "number" and v > 0 and v < MAX_JOINTS then count_fn = cand; break end
	end
	for _, cand in ipairs({ "getJointByIndex", "get_JointByIndex", "getJoint", "get_Joint" }) do
		local ok, v = pcall(function() return probe_joint:call(cand, 0) end)
		if ok and v ~= nil then index_fn = cand; break end
	end
	if not count_fn or not index_fn then return nil, { count_fn = count_fn, index_fn = index_fn } end
	local n = probe_joint:call(count_fn)
	local out, seen = {}, {}
	for i = 0, math.min(n, MAX_JOINTS) - 1 do
		local ok, j = pcall(function() return probe_joint:call(index_fn, i) end)
		if ok and j then
			local okn, nm = pcall(function() return j:call("get_Name") end)
			if okn and type(nm) == "string" and not seen[nm] then
				seen[nm] = true
				out[#out + 1] = { name = nm, joint = j }
			end
		end
	end
	return out, { count_fn = count_fn, index_fn = index_fn, count = n }
end

local joints = {}   -- { {name=, joint=}, ... }

-- ── 冻结 idle 动画 ────────────────────────────────────────────────────────
-- 编辑器预览一直在播 idle，任何快照 diff 都会被动画淹没。via.motion.Layer:set_Speed(0)
-- 把 clip 停在当前帧（AffinityBar 的 hold 就是这么做的），采完恢复。

local motion_layers = {}   -- { {layer=, speed=} }

local function find_motion_in(go, depth)
	if go == nil or depth > 3 then return nil end
	local okt, tr = pcall(function() return go:call("get_Transform") end)
	if not okt or tr == nil then return nil end
	local okc, child = pcall(function() return tr:get_Child() end)
	local n = 0
	while okc and child and n < 32 do
		n = n + 1
		local okg, cgo = pcall(function() return child:get_GameObject() end)
		if okg and cgo then
			local okm, m = pcall(function()
				return cgo:call("getComponent(System.Type)", sdk.typeof("via.motion.Motion"))
			end)
			if okm and m ~= nil then return m end
			local deeper = find_motion_in(cgo, depth + 1)
			if deeper then return deeper end
		end
		local okn, nxt = pcall(function() return child:get_Next() end)
		if not okn then break end
		child = nxt
	end
	return nil
end

local function freeze_motion()
	motion_layers = {}
	local motion = nil
	if preview_obj then
		local ok, m = pcall(function()
			return preview_obj:call("getComponent(System.Type)", sdk.typeof("via.motion.Motion"))
		end)
		if ok and m ~= nil then motion = m end
		if motion == nil then motion = find_motion_in(preview_obj, 0) end
	end
	if motion == nil then return false end
	for i = 0, 15 do
		local ok, layer = pcall(function() return motion:call("getLayer", i) end)
		if ok and layer ~= nil then
			local oks, sp = pcall(function() return layer:call("get_Speed") end)
			local speed = oks and type(sp) == "number" and sp or 1.0
			pcall(function() layer:call("set_Speed", 0.0) end)
			motion_layers[#motion_layers + 1] = { layer = layer, speed = speed }
		end
	end
	return #motion_layers > 0
end

local function restore_motion()
	for _, e in ipairs(motion_layers) do
		pcall(function() e.layer:call("set_Speed", e.speed) end)
	end
	motion_layers = {}
end

-- 每次快照都按名字重新取关节：apply 可能重建预览模型，缓存的引用会失效
local function snapshot()
	local out, n = {}, 0
	for _, e in ipairs(joints) do
		local ok, j = pcall(function() return root:getJointByName(e.name) end)
		if ok and j then
			e.joint = j
		else
			j = e.joint
		end
		if j then
			local okp, p = pcall(function() return j:call("get_LocalPosition") end)
			local okr, r = pcall(function() return j:call("get_LocalRotation") end)
			local oks, s = pcall(function() return j:call("get_LocalScale") end)
			local cp = okp and p and comps(p) or nil
			local cr = okr and r and comps(r) or nil
			local cs = oks and s and comps(s) or nil
			if cp or cr or cs then
				n = n + 1
				out[n] = { name = e.name, p = cp, r = cr, s = cs }
			end
		end
	end
	return out
end

local function diff(base_list, probe_list)
	local base_by = {}
	for _, b in ipairs(base_list) do base_by[b.name] = b end
	local changed = {}
	for _, pb in ipairs(probe_list) do
		local bb = base_by[pb.name]
		if bb then
			local ang, dq = 0, nil
			if bb.r and pb.r and bb.r.w and pb.r.w then
				dq = qdelta(bb.r, pb.r)
				ang = qangle_deg(dq)
			end
			local dpx, dpy, dpz = 0, 0, 0
			if bb.p and pb.p then
				dpx = (pb.p.x or 0) - (bb.p.x or 0)
				dpy = (pb.p.y or 0) - (bb.p.y or 0)
				dpz = (pb.p.z or 0) - (bb.p.z or 0)
			end
			local rsx, rsy, rsz = 1, 1, 1
			if bb.s and pb.s then
				if (bb.s.x or 0) ~= 0 then rsx = (pb.s.x or 0) / bb.s.x end
				if (bb.s.y or 0) ~= 0 then rsy = (pb.s.y or 0) / bb.s.y end
				if (bb.s.z or 0) ~= 0 then rsz = (pb.s.z or 0) / bb.s.z end
			end
			local moved = math.abs(dpx) > EPS_P or math.abs(dpy) > EPS_P or math.abs(dpz) > EPS_P
			local turned = ang > EPS_DEG
			local scaled = math.abs(rsx - 1) > EPS_S or math.abs(rsy - 1) > EPS_S or math.abs(rsz - 1) > EPS_S
			if moved or turned or scaled then
				changed[#changed + 1] = {
					bone = pb.name,
					ang = r6(ang),
					dp = moved and { r6(dpx), r6(dpy), r6(dpz) } or nil,
					dq = turned and { r6(dq.x), r6(dq.y), r6(dq.z), r6(dq.w) } or nil,
					ds = scaled and { r6(rsx), r6(rsy), r6(rsz) } or nil,
					probe = { p = pb.p, r = pb.r, s = pb.s },
					base = { p = bb.p, r = bb.r, s = bb.s },
				}
			end
		end
	end
	table.sort(changed, function(a, b) return (a.ang or 0) > (b.ang or 0) end)
	return changed
end

-- ── 姿势字段读写 ──────────────────────────────────────────────────────────

local pose_fields = {}

local function read_num(obj, name)
	local v = get_field(obj, name)
	if type(v) == "number" then return v end
	if v ~= nil then
		local inner = get_field(v, "_Value")
		if type(inner) == "number" then return inner end
	end
	return nil
end

-- 写成功返回 (true, readback)
local function write_num(obj, name, value)
	local v = get_field(obj, name)
	if v == nil then return false, nil end
	if type(v) == "number" then
		set_field(obj, name, value)
		pcall(function() obj:call("set_" .. name:gsub("^_", ""), value) end)
		return true, read_num(obj, name)
	end
	local inner = get_field(v, "_Value")
	if type(inner) == "number" then
		pcall(function() v:call("set_Value", value) end)
		set_field(v, "_Value", value)
		return true, read_num(obj, name)
	end
	return false, nil
end

local function write_field(field, value)
	local okd, rbd = write_num(pretender_data, field.name, value)
	local okc, rbc = false, nil
	if pretender_ctx and pretender_ctx ~= pretender_data then
		okc, rbc = write_num(pretender_ctx, field.name, value)
	end
	return okd or okc, rbd, rbc
end

local function apply_all(value)
	for _, f in ipairs(pose_fields) do
		write_field(f, value)
	end
end

-- ── apply 路径 ────────────────────────────────────────────────────────────
-- A = 3.2 体型标定的完整链（restore + collectParam/copyContext + setupApplyEditScales）
-- B = 只 restore(context, pretender)
-- C = 只 setupApplyEditScales
-- D = 只 collectParam/copyContext（Transmogify 路径）
local function apply_path(p)
	if p == "A" or p == "B" then
		if body_editor and ctx and pretender_ctx then
			pcall(function() body_editor:call("restore(app.BodyEditContext, app.PretenderContext)", ctx, pretender_ctx) end)
		end
	end
	if p == "A" or p == "D" then
		if model_editor then
			pcall(function() model_editor:call("resetAllPresetNo") end)
			pcall(function() model_editor:call("collectParam", true) end)
			pcall(function() model_editor:call("copyContext") end)
		end
	end
	if p == "A" or p == "C" then
		if body_editor then pcall(function() body_editor:call("setupApplyEditScales") end) end
	end
end

-- ── 状态机 ────────────────────────────────────────────────────────────────

local started, armed, done = false, false, false
local discovery = {}
local result = {}
local ctl_snaps = {}      -- path -> 最近一次“零值控制”稳定快照
local jobs = {}
local job_idx = 1
local phase = 1
local wait = 0
local settle_prev = nil
local settle_tries = 0
local winner = nil
local gate_field = nil
local status_text = nil
local status_sub = nil
local status_color = 0xff66ff66
local init_error = nil

local function write_state(t)
	t.at = os.date("%Y-%m-%d %H:%M:%S")
	pcall(function() json.dump_file(STATE, t) end)
end

local function find_editor()
	local gui = sdk.get_managed_singleton("app.GuiManager")
	local ctrl = gui and get_field(gui, "_CharaEditCtrl") or nil
	local me = ctrl and ctrl:call("get_ModelEditor") or nil
	local preview = me and me:call("get_PreviewModelObj") or nil
	preview_obj = preview
	local be = preview and preview:call("getComponent(System.Type)", sdk.typeof("app.BodyEditor")) or nil
	local r = be and be:get_GameObject() and be:get_GameObject():get_Transform() or nil
	return be, r, me
end

local function build_jobs()
	jobs = {}
	-- 每条 apply 路径先跑“零值控制”，再跑“目标字段 +0.5”，同路径紧邻比对
	for _, p in ipairs({ "A", "B", "C", "D" }) do
		jobs[#jobs + 1] = { kind = "ctl", path = p }
		jobs[#jobs + 1] = { kind = "probe", field = gate_field, value = DELTA, path = p, gate = true }
	end
	-- sweep：胜出路径确定后补
end

local function add_sweep_jobs()
	for _, f in ipairs(pose_fields) do
		for _, v in ipairs(SWEEP) do
			jobs[#jobs + 1] = { kind = "ctl", path = winner }
			jobs[#jobs + 1] = { kind = "probe", field = f, value = v, path = winner }
		end
	end
end

local function init()
	body_editor, root, model_editor = find_editor()
	if not body_editor or not root then
		init_error = { stage = "no_editor", has_body_editor = body_editor ~= nil, has_root = root ~= nil }
		return false
	end
	ctx = get_field(body_editor, "_BodyEditContext")
	pretender_data = get_field(body_editor, "_PretenderData")
	pretender_ctx = get_field(body_editor, "_PretenderContext")
	if pretender_data == nil then
		init_error = { stage = "no_pretender_data", has_ctx = ctx ~= nil, has_pretender_ctx = pretender_ctx ~= nil }
		return false
	end

	discovery.body_editor_type = tname(body_editor)
	discovery.pretender_data = field_dump(pretender_data, 1)
	discovery.pretender_context = pretender_ctx and field_dump(pretender_ctx, 1) or nil
	discovery.pretender_ctx_type = pretender_ctx and tname(pretender_ctx) or nil
	discovery.body_editor_methods = method_names(body_editor, "retender")
	discovery.body_editor_apply_methods = method_names(body_editor, "apply")
	discovery.model_editor_methods = method_names(model_editor, "retender")
	discovery.model_editor_param_methods = method_names(model_editor, "param")
	discovery.body_editor_edit_methods = method_names(body_editor, "edit")
	discovery.body_editor_all_methods = method_names(body_editor, nil)

	-- 冻结 idle：diff 的前提是场景静止
	discovery.motion_frozen = freeze_motion()
	discovery.motion_layers = #motion_layers

	-- 性别线索：关节名在男女两种体型下都能解析（实测 126/127），只能靠字段判断
	local gui0 = sdk.get_managed_singleton("app.GuiManager")
	local ctrl0 = gui0 and get_field(gui0, "_CharaEditCtrl")
	local prev_obj = nil
	if model_editor then
		local okp, po = pcall(function() return model_editor:call("get_PreviewModelObj") end)
		if okp then prev_obj = po end
	end
	discovery.gender_sources = {
		prev_gender = field_dump(get_field(body_editor, "_PrevGender"), 1),
		chara_edit_ctrl = ctrl0 and field_dump(ctrl0, 0) or nil,
		preview_object = prev_obj and field_dump(prev_obj, 0) or nil,
	}

	-- 姿势字段：只探名字像姿势的，其余记进 skipped_fields 等人工确认
	local POSE_HINTS = { "age", "sex", "spine", "bend", "pose", "twist", "lean", "stance",
		"knee", "foot", "leg", "arm", "shoulder", "neck", "head", "torso", "hip", "waist", "chest" }
	local okf, fields = pcall(function() return pretender_data:get_type_definition():get_fields() end)
	if not okf or not fields then
		init_error = { stage = "no_fields", type = discovery.body_editor_type }
		return false
	end
	local all_num, matched = {}, {}
	for _, f in ipairs(fields) do
		local name = nil; pcall(function() name = f:get_name() end)
		if type(name) == "string" and name ~= "value__" then
			local v = read_num(pretender_data, name)
			if type(v) == "number" then
				all_num[#all_num + 1] = { name = name, orig = v }
				local ln = name:lower()
				for _, h in ipairs(POSE_HINTS) do
					if ln:find(h, 1, true) then
						matched[#matched + 1] = { name = name, orig = v }
						break
					end
				end
			end
		end
	end
	local chosen = #matched > 0 and matched or all_num
	if #chosen > 12 then
		local cut = {}
		for i = 1, 12 do cut[i] = chosen[i] end
		chosen = cut
	end
	pose_fields = chosen
	discovery.numeric_fields = all_num
	if #matched > 0 and #matched < #all_num then
		local kept = {}
		for _, a in ipairs(all_num) do
			local hit = false
			for _, m in ipairs(matched) do if m.name == a.name then hit = true; break end end
			if not hit then kept[#kept + 1] = a.name end
		end
		discovery.skipped_fields = kept
	end
	if #pose_fields == 0 then
		init_error = { stage = "no_numeric_fields", dump = discovery.pretender_data }
		return false
	end

	-- 关节清单：先试按索引枚举，失败回退 body-sliders.json
	joint_names = load_slider_joint_names()
	joint_names_src = "body-sliders"
	local probe_name = joint_names[1] or "Hip"
	local okj, probe_joint = pcall(function() return root:getJointByName(probe_name) end)
	local all, enum_debug = nil, nil
	if okj and probe_joint then
		all, enum_debug = enum_by_index(root, probe_joint)
		discovery.joint_type = tname(probe_joint)
		discovery.joint_methods = method_names(probe_joint, "joint")
	end
	discovery.joint_enum = enum_debug
	if all and #all > 0 then
		joints = all
		joint_names_src = "index"
	else
		joints = {}
		for _, name in ipairs(joint_names) do
			local ok2, j = pcall(function() return root:getJointByName(name) end)
			if ok2 and j then joints[#joints + 1] = { name = name, joint = j } end
		end
	end
	if #joints == 0 then
		init_error = { stage = "no_joints", probe = probe_name, enum = enum_debug }
		return false
	end

	-- tag：性别不能靠关节数（男女都解析同一批名字），也不能靠 _PrevGender（拿到的是哈希）。
	-- 用 _BodyEditContext._EditValues 的键数：女 32 / 男 29（3.2 校准实测）。
	local gender_raw = nil
	local pg = get_field(body_editor, "_PrevGender")
	if pg ~= nil then
		if type(pg) == "number" then gender_raw = pg
		else gender_raw = read_num(pg, "_Value") end
	end
	local edit_count = nil
	if ctx then
		local vals = get_field(ctx, "_EditValues")
		if vals ~= nil then
			local okn, n = pcall(function() return vals:get_size() end)
			if okn and type(n) == "number" and n > 0 then edit_count = n end
			if edit_count == nil then
				okn, n = pcall(function() return vals:get_Count() end)
				if okn and type(n) == "number" then edit_count = n end
			end
		end
	end
	discovery.edit_value_count = edit_count
	local tag
	if edit_count == 32 then tag = "F"
	elseif edit_count == 29 then tag = "M"
	elseif type(gender_raw) == "number" then tag = "g" .. tostring(math.floor(gender_raw))
	else tag = "run" end
	tag = tag .. "_" .. os.date("%m%d-%H%M%S")
	discovery.gender_raw = gender_raw
	discovery.gender_tag = tag

	result = {
		version = 2,
		at = os.date("%Y-%m-%d %H:%M:%S"),
		tag = tag,
		gender_raw = gender_raw,
		joint_source = joint_names_src,
		joint_count = #joints,
		delta = DELTA,
		sweep_values = SWEEP,
		assumed_neutral = 0,
		opts = { wait_frames = WAIT_FRAMES, settle_wait = SETTLE_WAIT, settle_max = SETTLE_MAX },
		discovery = discovery,
		fields = {},
		sweeps = {},
	}
	for _, f in ipairs(pose_fields) do
		result.fields[#result.fields + 1] = { name = f.name, orig = f.orig }
	end

	-- gate 字段：优先 _SpineBend（脊柱最直观），否则取第一个字段
	for _, f in ipairs(pose_fields) do
		if f.name == "_SpineBend" then gate_field = f end
	end
	gate_field = gate_field or pose_fields[1]

	build_jobs()
	write_state({ ok = true, stage = "init", jobs = #jobs, joints = #joints,
		fields = #pose_fields, tag = tag })
	return true
end

local function restore()
	if not body_editor or not pretender_data then return end
	for _, f in ipairs(pose_fields) do write_field(f, f.orig) end
	apply_path("A")
end

local function out_name()
	return OUT_PREFIX .. (result.tag or "run") .. ".json"
end

local function finish_ok()
	restore()
	restore_motion()
	done = true
	result.done = true
	local name = out_name()
	local okd = json.dump_file(name, result)
	write_state({ ok = true, stage = "done", file = name, dumped = okd,
		winner = winner, changed_total = result.changed_total })
	status_text = "测试结束 CALIBRATION DONE"
	status_sub = name .. "  winner=" .. tostring(winner) ..
		"  frozen=" .. tostring(discovery.motion_frozen)
	status_color = 0xff66ff66
	print("[dd2_pose_calib] done -> " .. name)
end

local function finish_fail(stage, extra)
	restore()
	restore_motion()
	done = true
	result.ok = false
	result.fail_stage = stage
	local name = out_name()
	json.dump_file(name, result)
	write_state({ ok = false, stage = stage, extra = extra, file = name, winner = winner })
	status_text = "无效果 NO EFFECT (" .. tostring(stage) .. ")"
	status_sub = "姿势字段驱动不了骨 → 需退化为手工近似"
	status_color = 0xff6666ff
	print("[dd2_pose_calib] fail: " .. tostring(stage))
end

local function run_job(job)
	apply_all(0)
	if job.kind == "probe" then
		local ok, rbd, rbc = write_field(job.field, job.value)
		job.readback = rbd or rbc
		if not ok then job.write_failed = true end
	end
	apply_path(job.path)
end

local function record_ctl(job, snap, unstable, res)
	ctl_snaps[job.path] = snap
	write_state({ ok = true, stage = "ctl", path = job.path, joints = #snap,
		settle = settle_tries, unstable = unstable or nil,
		noise_deg = res and res.ang or nil, noise_p = res and res.dp or nil })
end

local function record_probe(job, snap, unstable, res)
	local ctl = ctl_snaps[job.path]
	local changed = ctl and diff(ctl, snap) or {}
	local rec = {
		path = job.path,
		field = job.field.name,
		value = job.value,
		readback = job.readback,
		clamped = job.readback ~= nil and math.abs(job.readback - job.value) > 0.01,
		settle = settle_tries,
		unstable = unstable or nil,
		noise = res,
		write_failed = job.write_failed or nil,
		changed = #changed,
	}
	if job.gate then
		result.gate = result.gate or {}
		local top = {}
		for i = 1, math.min(#changed, 5) do top[i] = changed[i] end
		rec.top = top
		result.gate[#result.gate + 1] = rec
		if #changed > 0 and winner == nil then
			winner = job.path
			result.base_path = winner
			add_sweep_jobs()
			write_state({ ok = true, stage = "gate_winner", path = winner, changed = #changed,
				jobs = #jobs })
		else
			write_state({ ok = true, stage = "gate", path = job.path, changed = #changed,
				readback = job.readback })
		end
		return
	end
	rec.bones = changed
	result.sweeps[#result.sweeps + 1] = rec
	result.changed_total = (result.changed_total or 0) + #changed
	write_state({ ok = true, stage = "sweep", field = job.field.name, value = job.value,
		changed = #changed, index = job_idx, total = #jobs, winner = winner })
	print(string.format("[dd2_pose_calib] %s=%s changed=%d settle=%d (%d/%d)",
		tostring(job.field.name), tostring(job.value), #changed, settle_tries, job_idx, #jobs))
end

local function finish_job(job, snap, unstable, res)
	if job.kind == "ctl" then
		record_ctl(job, snap, unstable, res)
	else
		record_probe(job, snap, unstable, res)
	end
	job_idx = job_idx + 1
	phase = 1
	wait = 2
end

local start_down, abort_down = false, false

re.on_frame(function()
	local dstart = reframework:is_key_down(VK_START) == true   -- F7
	local dabort = reframework:is_key_down(VK_ABORT) == true   -- F10
	if dstart and not start_down and not started and not done then
		armed = true
		print("[dd2_pose_calib] armed by F7")
	end
	if dabort and not abort_down and not done and started then
		status_text = "测试中止 CALIBRATION ABORTED"
		status_color = 0xff6666ff
		restore()
		restore_motion()
		done = true
		result.ok = false
		result.fail_stage = "aborted"
		json.dump_file(out_name(), result)
		write_state({ ok = false, stage = "aborted" })
	end
	if status_text then
		pcall(function() draw.text(status_text, 60, 80, status_color) end)
	end
	if status_sub then
		pcall(function() draw.text(status_sub, 60, 100, status_color) end)
	end
	start_down, abort_down = dstart, dabort
end)

re.on_draw_ui(function()
	if not imgui then return end
	imgui.text("MME pose calibration v2 (Pretender)")
	imgui.text("F7 = start, F10 = abort")
	if not started then
		imgui.text(done and "finished/aborted" or (armed and "starting..." or "waiting for F7"))
	else
		local j = jobs[job_idx]
		imgui.text(string.format("%d/%d %s %s path=%s settle=%d winner=%s",
			job_idx, #jobs, tostring(j and j.kind), tostring(j and j.field and j.field.name),
			tostring(j and j.path), settle_tries, tostring(winner)))
	end
end)

re.on_application_entry("UpdateBehavior", function()
	if done then return end
	if not started then
		if not armed then return end
		started = true
		if not init() then
			write_state({ ok = false, stage = "init_failed", debug = init_error })
			status_text = "测试失败 INIT FAILED"
			status_sub = init_error and tostring(init_error.stage) or nil
			status_color = 0xff6666ff
			done = true
		end
		return
	end
	if wait > 0 then wait = wait - 1; return end

	if job_idx > #jobs then
		if winner == nil then
			finish_fail("no_path_changes_bones")
		else
			finish_ok()
		end
		return
	end

	local job = jobs[job_idx]
	if phase == 1 then
		run_job(job)
		settle_prev = nil
		settle_tries = 0
		status_text = string.format("RUNNING %d/%d %s %s", job_idx, #jobs, job.kind,
			tostring(job.field and job.field.name or ""))
		phase = 2
		wait = WAIT_FRAMES
		return
	elseif phase == 2 then
		-- 判稳：apply 后是渐近收敛，用“相邻两帧残差小于阈值”判稳，而不是要求位级相同。
		-- 残差照样写进 JSON，超时也接受最后一帧但打上 unstable，不丢弃整轮数据。
		local snap = snapshot()
		if settle_prev then
			local d = diff(settle_prev, snap)
			local ang, dp, ds = residuals(d)
			local res = { ang = r6(ang), dp = r6(dp), ds = r6(ds) }
			if ang <= SETTLE_DEG and dp <= SETTLE_DP then
				finish_job(job, snap, false, res)
				return
			end
			settle_tries = settle_tries + 1
			if settle_tries >= SETTLE_MAX then
				finish_job(job, snap, true, res)
				return
			end
			settle_prev = snap
			wait = SETTLE_WAIT
			return
		end
		settle_prev = snap
		settle_tries = 1
		wait = SETTLE_WAIT
	end
end)
