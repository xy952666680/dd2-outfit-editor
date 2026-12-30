-- MME 编辑探针: 一次导出全部装备样式（上衣/裤子/头盔/披风/背包/面饰/内衣）+ NPC 名字/在场清单
-- 输出只有一份：reframework/data/dd2_outfit_probe.json
--   complete = true  → 整轮跑完、样式表 + npc 段都填好了
--   complete = false → 没跑完/失败（stage / missing 说明卡在哪一步，如 missing_enum / no_edit_manager / timeout）
-- 编辑器只看这一份文件的 complete 判「数据完整不完整」，不再有第二份 json 或状态文件。
-- 说明：原来的 probe12 + probe13 合并成这一份；分类靠 key 前缀（Tops|Tops_205|Female），
--       编辑器按前缀分流，所以单文件即可。
local function enum_table(tn)
	local fwd, rev = {}, {}
	local t = sdk.find_type_definition(tn)
	if t == nil then return fwd, rev end
	for _, f in ipairs(t:get_fields()) do
		local ok, n, v = pcall(function() return f:get_name(), f:get_data(nil) end)
		if ok and v ~= nil and n ~= "value__" then
			local num = tonumber(v)
			if num then fwd[n] = num; rev[num] = n end
		end
	end
	return fwd, rev
end

-- 失败上报：写进同一份 dd2_outfit_probe.json，complete=false + stage/missing。
-- 编辑器读 complete 判数据是否完整；后面若跑成功会整份改写为 complete=true。
local function report(stage, missing)
	pcall(function()
		json.dump_file("dd2_outfit_probe.json", {
			complete = false,
			stage = stage,
			missing = missing or {},
			at = os.date("%Y-%m-%d %H:%M:%S"),
		})
	end)
	print("[dd2_outfit_probe] fail stage=" .. tostring(stage))
end

local res = { styles = {}, enums = {}, missing = {}, enum_names = {}, part_flags = {} }
local rev = {}

local ENUMS = {
	-- 上衣 / 裤子
	"app.TopsStyle", "app.TopsWbMeshID", "app.TopsWbSkinID", "app.TopsBdSkinID",
	"app.TopsBtMeshID", "app.TopsAmMeshID", "app.TopsBdMeshID", "app.TopsAmSkinID",
	"app.TopsBtSkinID", "app.PantsStyle", "app.PantsLgMeshID", "app.PantsWlMeshID",
	"app.PantsLgSkinID", "app.PantsWlSkinID", "app.Gender",
	-- 头盔 / 披风 / 背包 / 面饰 / 内衣
	"app.HelmStyle", "app.MantleStyle", "app.BackpackStyle", "app.FacewearStyle", "app.UnderwearStyle",
	"app.HelmMeshID", "app.HelmSkinID", "app.MantleMeshID", "app.MantleSkinID",
	"app.BackpackMeshID", "app.BackpackSkinID",
	"app.HelmPartsEnable", "app.MantlePartsEnable",
}

-- 位表枚举（掩码页的「全选 / 单部位」表）：跟样式数据一起导出，
-- 编辑器就不用再在仓库里维护 res/partflags.json。
-- 注意：这些是 64 位值，Lua 的 number 只有 53 位精度，所以一律按字符串导出，
-- 编辑器侧用 long 解析；ALL 这种「多个位或起来」的值会由编辑器按单 bit 重算。
local ENUM_FLAGS = {
	"app.HandPartFlags",
	"app.TopsAmPartFlags", "app.TopsBdPartFlags", "app.TopsBtPartFlags", "app.TopsWbPartFlags",
	"app.PantsLgPartFlags", "app.PantsWlPartFlags",
}

for _, tn in ipairs(ENUM_FLAGS) do
	local t = sdk.find_type_definition(tn)
	local short = tn:gsub("^app%.", "")
	if t ~= nil then
		local bag = {}
		for _, f in ipairs(t:get_fields()) do
			local ok, n, v = pcall(function() return f:get_name(), f:get_data(nil) end)
			if ok and v ~= nil and n ~= "value__" then
				local txt = tostring(v)
				-- Variant 打出来是整数字面量就直接留字符串（保 64 位精度）
				if txt:match("^-?%d+$") then
					bag[n] = txt
				else
					-- 退路：能 tonumber 且没超出 2^53 的，用整数写法（超了的宁可不要，别写错值）
					local num = tonumber(v)
					if num ~= nil and math.floor(num) == num and math.abs(num) < 9007199254740992 then
						bag[n] = string.format("%d", num)
					end
				end
			end
		end
		if next(bag) ~= nil then res.part_flags[short] = bag end
	end
end

for _, tn in ipairs(ENUMS) do
	local fwd, rv = enum_table(tn)
	local short = tn:gsub("^app%.", "")
	if #fwd == 0 then
		res.missing[#res.missing + 1] = short
		res.enums[short] = "missing"
	else
		res.enums[short] = "ok"
		res.enum_names[short] = fwd          -- 名称 -> 数值，用来核对“某个编号到底是不是样式”
	end
	rev[short] = rv
end

if #res.missing > 0 then
	-- 少了枚举基本就导出不出东西，明确告诉编辑器缺哪些
	report("missing_enum", res.missing)
end

-- 数字 -> 名字：只在 MeshID / SkinID 里反查，避开样式号撞车
local function resolve(num)
	local hits = {}
	for short, rv in pairs(rev) do
		if short ~= "Gender" and rv[num] and (short:find("MeshID") or short:find("SkinID")) then
			hits[#hits + 1] = rv[num]
		end
	end
	return (#hits > 0) and hits[1] or nil
end

-- 物品名（跟着游戏当前语言）
local function item_name_for(kind, style_value)
	local im = sdk.get_managed_singleton("app.ItemManager")
	if im == nil then return nil end
	local ok, p = pcall(function() return im:call("getItemData(app." .. kind .. ")", style_value) end)
	if not ok or p == nil then return nil end
	local ok2, nm = pcall(function() return p:call("get_Name") end)
	if not ok2 or nm == nil then ok2, nm = pcall(function() return p._Name end) end
	if not ok2 or nm == nil then return nil end
	nm = tostring(nm)
	if nm == "" or nm == "Invalid" then return nil end
	return nm
end

local JOBS = {
	{ db = "_TopsDB",      kind = "TopsStyle",      style_key = "_TopsStyle",      prefix = "Tops" },
	{ db = "_PantsDB",     kind = "PantsStyle",     style_key = "_PantsStyle",     prefix = "Pants" },
	{ db = "_HelmDB",      kind = "HelmStyle",      style_key = "_HelmStyle",      prefix = "Helm" },
	{ db = "_MantleDB",    kind = "MantleStyle",    style_key = "_MantleStyle",    prefix = "Mantle" },
	{ db = "_BackpackDB",  kind = "BackpackStyle",  style_key = "_BackpackStyle",  prefix = "Backpack" },
	{ db = "_FacewearDB",  kind = "FacewearStyle",  style_key = "_Style", alt_key = "_FacewearStyle", prefix = "Facewear" },
	{ db = "_UnderwearDB", kind = "UnderwearStyle", style_key = "_Style", alt_key = "_UnderwearStyle", prefix = "Underwear" },
}

local ticks, done = 0, false
re.on_application_entry("UpdateBehavior", function()
	if done then return end
	ticks = ticks + 1
	if ticks % 180 ~= 0 then return end

	local mgr = sdk.get_managed_singleton("app.CharacterEditManager")
	if mgr == nil then
		if ticks == 3600 then report("no_edit_manager") end   -- 约 1 分钟还没进角色编辑
		return
	end

	local ok, err = pcall(function()
		-- 性别枚举：能读到就用游戏的，读不到退回已知的两个常量
		local genders = {}
		local g = rev["Gender"] or {}
		for num, nm in pairs(g) do
			if nm == "Female" or nm == "Male" then genders[#genders + 1] = { num, nm } end
		end
		if #genders == 0 then
			genders = { { 2776536455, "Male" }, { 1910070090, "Female" } }
		end

		local filled = 0
		for _, job in ipairs(JOBS) do
			local style_rev = rev[job.kind] or {}
			local db_by_gender = mgr[job.db]
			if db_by_gender ~= nil then
				for _, gpair in ipairs(genders) do
					local gnum, gname = gpair[1], gpair[2]
					local db = db_by_gender[gnum]
					if db ~= nil and db:call("get_Count") > 0 then
						filled = filled + 1
						for _, eo in pairs(db._entries) do
							local e = eo.value
							if e ~= nil then
								local raw = nil
								pcall(function() raw = tonumber(e[job.style_key]) end)
								if raw == nil and job.alt_key then
									pcall(function() raw = tonumber(e[job.alt_key]) end)
								end
								if raw ~= nil then
									local sname = style_rev[raw] or ("Unknown_" .. tostring(raw))
									local key = job.prefix .. "|" .. sname .. "|" .. gname
									local row = {
										style_name = sname,
										gender = gname,
										style_no = tonumber((sname:match("_(%d+)$"))),
									}
									pcall(function() row.item = item_name_for(job.kind, raw) end)
									for _, f in ipairs(e:get_type_definition():get_fields()) do
										local fn = f:get_name()
										local ok4, fv = pcall(function() return e[fn] end)
										if ok4 and fv ~= nil then
											local num = tonumber(fv)
											row[fn] = num ~= nil and num or tostring(fv)
											if num ~= nil and (fn:find("MeshID") or fn:find("SkinID")) then
												local rn = resolve(num)
												if rn then row[fn .. "@"] = rn end
											end
										end
									end
									res.styles[key] = row
								end
							end
						end
					end
				end
			end
		end

		-- ── NPC 名字 ──────────────────────────────────────────────────────
		-- 名字是本地化文本（跟着游戏当前语言），盘里的 .msg 是编码的、读不出明文，
		-- 所以让游戏自己给。名字到底挂在哪个字段 / 方法上没有离线依据（RSZ 只有字段没有方法），
		-- 因此这里既抓在场 NPC，也把这几个类型的**字段名 + 方法名清单**一起 dump：
		-- 下一版按清单认入口，不猜。
		-- ── NPC 名字（一次抓全：活体全字段 + 反射全表，不筛关键字）────────────
		-- 盘里的 .msg 是编码的、读不出明文 → 让游戏自己给。名字挂在哪个类上离线查不到，
		-- 所以这版不按关键字筛：种子类型的**全部字段+方法**照抄，再顺着字段类型递归两层，
		-- 新命中的类同样全抄；活体 NPC 的每个字段也全量取值。一趟抓完，别再一趟一趟加。
		-- ── NPC 名字（照 Transmogify 实测链，一次抓全，不再留探索代码）──────
		--   app.NPCManager:get_CharacterDataDict() → Dictionary<CharacterID, CharacterData>
		--   entry:get_Normal() → 记录数组 → record:get_Name() = 本地化名字
		--   顺带记 appearance / costume（同一份记录里就有）
		local npc = { names = {} }
		res.npc = npc
		-- entry:get_Normal() 是集合：Transmogify 实测是先 GetEnumerator → MoveNext → get_Current；
		-- 光调 normal:get_elements() 拿不到（b1f1be5 清理探索代码时踩过：pcall 吞掉错 → records 全空）。
		local function npc_records(v)
			local out = {}
			if v == nil then return out end
			pcall(function()
				local it = v:GetEnumerator()
				while it:call("MoveNext") do
					local cur = it:call("get_Current")
					if cur ~= nil then out[#out + 1] = cur end
				end
			end)
			if #out > 0 then return out end
			pcall(function()
				local arr = v:get_elements()
				if type(arr) == "table" then for _, item in ipairs(arr) do out[#out + 1] = item end end
			end)
			if #out > 0 then return out end
			local okc, n = pcall(function() return v:call("get_Count") end)
			if okc and type(n) == "number" then
				for i = 0, math.min(n, 64) - 1 do
					local ok1, item = pcall(function() return v:call("get_Item(System.Int32)", i) end)
					if not ok1 or item == nil then ok1, item = pcall(function() return v:call("get_Item", i) end) end
					if ok1 and item ~= nil then out[#out + 1] = item end
				end
			end
			return out
		end
		local ok_npc, err_npc = pcall(function()
			local mgr = sdk.get_managed_singleton("app.NPCManager")
			if mgr == nil then npc.error = "no NPCManager"; return end
			local okS, setup = pcall(function() return mgr:call("get_IsDataSetup") end)
			npc.is_data_setup = (setup == true)
			local okd, dict = pcall(function() return mgr:call("get_CharacterDataDict") end)
			if not okd or dict == nil then npc.error = "no CharacterDataDict"; return end
			local okc, cnt = pcall(function() return dict:call("get_Count") end)
			npc.dict_count = okc and cnt or -1
			local it = dict:GetEnumerator()
			while it:call("MoveNext") do
				local cur = it:call("get_Current")
				if cur ~= nil then
					local id = tostring(cur:call("get_Key"))
					local val = cur:call("get_Value")
					local row = { id = id, records = {} }
					local okn, normal = pcall(function() return val:call("get_Normal") end)
					if okn and normal ~= nil then
						local recs = npc_records(normal)
						if #recs == 0 then npc.empty_normal = (npc.empty_normal or 0) + 1 end
						for _, rec in ipairs(recs) do
							local okr, name = pcall(function() return rec:call("get_Name") end)
							local oka, app = pcall(function() return rec:call("get_AppearanceID") end)
							local okk, cos = pcall(function() return rec:call("get_CostumeID") end)
							row.records[#row.records + 1] = {
								name = okr and tostring(name) or "",
								appearance = oka and tostring(app) or "",
								costume = okk and tostring(cos) or "" }
						end
					end
					npc.names[#npc.names + 1] = row
				end
			end
			npc.name_count = #npc.names
		end)
		if not ok_npc then npc.error = tostring(err_npc) end
		-- 名字一条都没抓到（例：探针在捏人界面里跑，CharacterData 在、但 get_Normal() 是空的 → records 全是 null）：
		-- 不能把上一份好名字覆盖掉，读旧 dd2_outfit_probe.json 的 npc 段保留。
		local npc_named = 0
		for _, row in ipairs(npc.names) do
			if row.records ~= nil then npc_named = npc_named + 1 end
		end
		npc.named = npc_named
		if npc_named == 0 then
			pcall(function()
				local old = json.load_file("dd2_outfit_probe.json")
				if old ~= nil and old.npc ~= nil and old.npc.names ~= nil then
					local old_named = 0
					for _, row in ipairs(old.npc.names) do
						if row.records ~= nil and #row.records > 0 then old_named = old_named + 1 end
					end
					if old_named > 0 then
						res.npc = old.npc
						res.npc.kept_old = true
						print("[dd2_outfit_probe] npc names empty this run, kept previous (" .. old_named .. ")")
					end
				end
			end)
		end
		print("[dd2_outfit_probe] npc names=" .. tostring(npc.name_count or 0) ..
			(npc.error and (" error=" .. npc.error) or ""))
		if not ok_npc then
			res.npc_error = tostring(err_npc)
			print("[dd2_outfit_probe] npc failed: " .. tostring(err_npc))
		end

		res.count, res.named = 0, 0
		for _, row in pairs(res.styles) do
			res.count = res.count + 1
			if row.item ~= nil then res.named = res.named + 1 end
		end
		res.db_ok = filled > 0
	end)

	if ok and res.db_ok then
		done = true
		res.complete = true
		json.dump_file("dd2_outfit_probe.json", res)
		print("[dd2_outfit_probe] ok styles=" .. tostring(res.count) .. " named=" .. tostring(res.named))
	elseif ticks > 14400 then
		done = true
		res.complete = false
		res.stage = "timeout"
		json.dump_file("dd2_outfit_probe.json", res)
		print("[dd2_outfit_probe] timeout, partial=" .. tostring(res.count))
	else
		print("[dd2_outfit_probe] retry: " .. tostring(err))
	end
end)
