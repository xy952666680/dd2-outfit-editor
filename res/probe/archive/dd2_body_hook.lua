-- MME 体型探针 #8：hook 游戏自己的「应用编辑缩放」函数，抓它真正下发的每关节数值
--
-- 依据（全部来自探针 #7 的实测类型定义，不是猜）：
--   app.BodyEditor.setupApplyEditScales() -> void          每帧/每次改值后把编辑缩放应用到骨架
--   app.BodyEditor._CharacterBuilder      app.CharacterBuilder   构建结果（每关节数据应该在这里）
--   app.BodyEditor._ContextHolder         app.ContextHolder
--   app.BodyEditor._RetargetController    app.retarget.RetargetController
--   app.CharacterEditManager.getBodyEditJointScale(app.Gender)
--        -> Dictionary<uint edit, Dictionary<uint joint, app.EditTable.JointEditData>>   ← 表本体
--
-- 用法：进捏人「详细编辑」→ Insert → Reset Scripts → 拖任意一个滑块 → F9
-- 输出：reframework/data/dd2_body_hook.json

local OUT = "dd2_body_hook.json"
local STATE = "dd2_body_hook_state.json"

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

local function dict_pairs(dict, max_items)
	local out = {}
	if dict == nil then return out end
	local ok, iter = pcall(function() return dict:call("System.Collections.IEnumerable.GetEnumerator()") end)
	if not ok or iter == nil then return out end
	local n = 0
	while n < (max_items or 2000) do
		local okm, more = pcall(function() return iter:MoveNext() end)
		if not okm or more == false then break end
		local cur
		pcall(function() cur = iter._current end)
		if cur == nil then break end
		local k, v
		pcall(function() k = cur.key end)
		pcall(function() v = cur.value end)
		if k == nil and v == nil then break end
		n = n + 1
		out[n] = { k = k, v = v }
	end
	return out
end

local function is_dict(v)
	local tn = tname(v)
	return tn ~= nil and tn:find("Dictionary") ~= nil
end

local function size_of(v)
	local n
	local ok = pcall(function() n = v:get_size() end)
	if ok and type(n) == "number" then return n end
	local ok2 = pcall(function() n = v:get_Length() end)
	if ok2 and type(n) == "number" then return n end
	if is_dict(v) then return #dict_pairs(v, 300) end
	return nil
end

local function vec_of(v)
	local comp, has = {}, false
	for _, k in ipairs({ "x", "y", "z", "w" }) do
		local okc, c = pcall(function() return v[k] end)
		if okc and type(c) == "number" then comp[k] = c; has = true end
	end
	if has then return comp end
	return nil
end

local function dump(v, depth, seen, budget)
	if v == nil then return nil end
	local tv = type(v)
	if tv ~= "userdata" then return v end
	local comp = vec_of(v)
	if comp then return comp end
	local tn = tname(v)
	if tn == nil then return "<no-type>" end
	seen = seen or {}
	budget = budget or { n = 0 }
	budget.n = budget.n + 1
	if budget.n > 40000 then return "<budget>" end
	seen[tn] = (seen[tn] or 0) + 1
	if seen[tn] > 2000 then return "<many:" .. tn .. ">" end

	if is_dict(v) then
		local out = { __type = tn, entries = {} }
		for _, kv in ipairs(dict_pairs(v, 300)) do
			out.entries[#out.entries + 1] = {
				k = dump(kv.k, depth - 1, seen, budget),
				v = depth > 0 and dump(kv.v, depth - 1, seen, budget) or "<depth>",
			}
		end
		return out
	end

	local n = size_of(v)
	if n ~= nil and n <= 400 then
		local out = { __type = tn, n = n, items = {} }
		for i = 0, math.min(n, 400) - 1 do
			local el
			pcall(function() el = v[i] end)
			out.items[#out.items + 1] = depth > 0 and dump(el, depth - 1, seen, budget) or "<depth>"
		end
		return out
	end

	if depth <= 0 then return "<obj:" .. tn .. ">" end
	local okf, fields = pcall(function() return v:get_type_definition():get_fields() end)
	if not okf or fields == nil then return "<no-fields:" .. tn .. ">" end
	local out = { __type = tn }
	for _, f in ipairs(fields) do
		local fn
		pcall(function() fn = f:get_name() end)
		if fn and fn ~= "value__" and not fn:find("^__") then
			local fv
			pcall(function() fv = f:get_data(v) end)
			if fv ~= nil then out[fn] = dump(fv, depth - 1, seen, budget) end
		end
	end
	return out
end

local function typedef_info(full_name)
	local ok, td = pcall(function() return sdk.find_type_definition(full_name) end)
	if not ok or td == nil then return nil end
	local info = { name = full_name, fields = {}, methods = {} }
	local okf, fields = pcall(function() return td:get_fields() end)
	if okf and fields then
		for _, f in ipairs(fields) do
			local fn, ft
			pcall(function() fn = f:get_name() end)
			pcall(function() ft = f:get_type():get_full_name() end)
			if fn then info.fields[#info.fields + 1] = { n = fn, t = ft } end
		end
	end
	local okm, methods = pcall(function() return td:get_methods() end)
	if okm and methods then
		for _, m in ipairs(methods) do
			local mn, mr
			pcall(function() mn = m:get_name() end)
			pcall(function() mr = m:get_return_type():get_full_name() end)
			if mn then info.methods[#info.methods + 1] = { n = mn, ret = mr } end
		end
	end
	return info
end

local armed, done = false, false
local pending, captured = nil, 0
local status_text, status_color = nil, nil
local f9_down = false
local last_call_at = 0

-- 装 hook
local hod, hook_err = nil, nil
do
	local ok, td = pcall(function() return sdk.find_type_definition("app.BodyEditor") end)
	local m = nil
	if ok and td then
		local okm, mm = pcall(function() return td:get_method("setupApplyEditScales") end)
		if okm then m = mm end
	end
	if m == nil then
		hook_err = "method_not_found"
	else
		local okh, res = pcall(function()
			return sdk.hook(m,
				function(args)
					if armed and pending == nil then
						pcall(function() pending = sdk.to_managed_object(args[2]) end)
					end
					return sdk.PreHookResult.CALL_ORIGINAL
				end,
				function(retval) return sdk.PreHookResult.CALL_ORIGINAL end)
		end)
		if okh then hod = res else hook_err = "hook_failed:" .. tostring(res) end
	end
end

local function write_dump(be)
	local res = { at = os.date("%Y-%m-%d %H:%M:%S"), editor_type = tname(be), typedefs = {} }

	-- 编辑器身上的四个关键引用，深挖
	res.editor = dump(be, 4, {}, { n = 0 })

	local cb = get_field(be, "_CharacterBuilder")
	if cb ~= nil then res.character_builder = dump(cb, 6, {}, { n = 0 }) end
	local holder = get_field(be, "_ContextHolder")
	if holder ~= nil then res.context_holder = dump(holder, 4, {}, { n = 0 }) end
	local retarget = get_field(be, "_RetargetController")
	if retarget ~= nil then res.retarget_controller = dump(retarget, 4, {}, { n = 0 }) end
	local ctx = get_field(be, "_BodyEditContext")
	if ctx ~= nil then res.body_edit_context = dump(ctx, 3, {}, { n = 0 }) end

	-- 表本体（edit → joint → JointEditData），这次连类型定义一起拿
	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	if mgr ~= nil then
		for _, m in ipairs({ "get_BodyScaleFormula", "getCh220BodyEditScales" }) do
			local okc, v = pcall(function() return mgr:call(m) end)
			if okc and v ~= nil then res[m] = dump(v, 3, {}, { n = 0 }) end
		end
	end

	-- 全部滑块 ID 的名字 ↔ hash（脸部位置这类之前被丢掉的就在这里面）
	res.body_edit_ids = {}
	local okid, tid = pcall(function() return sdk.find_type_definition("app.CharacterEditDefine.BodyEditID") end)
	if okid and tid then
		local okfs, fs = pcall(function() return tid:get_fields() end)
		if okfs and fs then
			for _, f in ipairs(fs) do
				local fn, fv
				pcall(function() fn = f:get_name() end)
				pcall(function() fv = f:get_data(nil) end)
				if fn and type(fv) == "number" and fn ~= "value__" then
					res.body_edit_ids[#res.body_edit_ids + 1] = { name = fn, hash = fv }
				end
			end
		end
	end
	if #res.body_edit_ids == 0 then
		-- 有的版本是静态字段挂在别的类型上，退一步：把类型名也记下来供排查
		res.body_edit_ids_err = "no_fields"
	end

	for _, ty in ipairs({
		"app.EditTable.JointEditData",
		"app.CharacterEditDefine.FusionValue",
		"app.CharacterEditDefine.EditValue",
		"app.CharacterBuilder",
	}) do
		local info = typedef_info(ty)
		if info then res.typedefs[ty] = info end
	end

	local okw = json.dump_file(OUT, res)
	write_state({ ok = okw, stage = "done", editor = res.editor_type, ids = #res.body_edit_ids })
	print("[dd2_body_hook] dumped, ok=" .. tostring(okw))
	status_text = "DONE  hook dump / 滑块 ID " .. tostring(#res.body_edit_ids)
	status_color = 0xff66ff66
end

re.on_frame(function()
	if hook_err and not status_text then
		status_text = "HOOK FAILED: " .. hook_err
		status_color = 0xffff6666
		write_state({ ok = false, stage = hook_err })
	end

	local d9 = false
	pcall(function() d9 = reframework:is_key_down(0x78) == true end)   -- F9
	if d9 and not f9_down then armed = true; status_text = "armed: 拖一下滑块"; status_color = 0xffffff66 end
	f9_down = d9

	if pending and not done then
		done = true
		pcall(write_dump, pending)
	end

	if status_text then
		pcall(function() draw.text(status_text, 60, 80, status_color) end)
	end
end)

re.on_draw_ui(function()
	if not imgui then return end
	imgui.text("MME body hook")
	imgui.text(hook_err and ("hook error: " .. hook_err) or (done and "done" or (armed and "waiting for apply..." or "F9 = arm")))
end)

re.on_script_reset(function()
	if hod then pcall(function() sdk.unhook(hod) end) end
end)
